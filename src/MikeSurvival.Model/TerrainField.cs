using System;
using System.Collections.Concurrent;
using System.Collections.Generic;
using System.Threading;

namespace MikeSurvival.Model;

/// <summary>Macro-scale mountain range layout used by <see cref="TerrainField"/>.</summary>
public enum TerrainTopographyProfile
{
    RepeatingMassifs = 0,
    ContinentalDivideSpine = 1,
}

/// <summary>
/// Unbounded, deterministic procedural wilderness geology field: computes
/// continuous elevation, slope, aspect, and surface classification for any
/// (X, Z) coordinate from a world seed with zero pregeneration. Uses
/// domain-warped ridged multifractal mountain chains, carved drainage valleys,
/// winding valley-contour trails, and aspect-aware snowlines so both the body
/// simulation and any streaming 3D shell read identical ground forever.
/// </summary>
public sealed class TerrainField
{
    // Geological macro-relief scales (Colorado Front Range open-valley mountain ranges).
    private static readonly Fraction WaterTableElevMeters = Fraction.Of(4.0);
    private static readonly Fraction DomainWarpFreqPerMeter = Fraction.Of(0.00085);
    private static readonly Fraction DomainWarpAmpMeters = Fraction.Of(260.0);
    private static readonly Fraction TrunkCanyonPhaseOffsetMeters = Fraction.Of(340.0);
    private static readonly Fraction TrunkCanyonWaveFreqRadPerMeter = Fraction.Of(Math.PI / 1400.0);
    private static readonly Fraction TrunkAlongValleyFreqPerMeter = Fraction.Of(0.00115);
    private static readonly Fraction TrunkFloorMinElevMeters = Fraction.Of(3.2);
    private static readonly Fraction TrunkFloorWaveAmpMeters = Fraction.Of(4.8);
    private static readonly Fraction TrunkValleyRiseMeters = Fraction.Of(36.0);
    private static readonly Fraction MajorValleyCellMeters = Fraction.Of(1900.0);
    private static readonly Fraction MajorValleyOffsetXMeters = Fraction.Of(420.0);
    private static readonly Fraction MajorValleyOffsetZMeters = Fraction.Of(310.0);
    private static readonly Fraction MajorValleyBenchMeters = Fraction.Of(24.0);
    private static readonly Fraction TributaryValleyCellMeters = Fraction.Of(680.0);
    private static readonly Fraction TributaryValleyOffsetXMeters = Fraction.Of(210.0);
    private static readonly Fraction TributaryValleyOffsetZMeters = Fraction.Of(540.0);
    private static readonly Fraction MassifReliefMeters = Fraction.Of(290.0);
    private static readonly Fraction CirqueMinElevMeters = Fraction.Of(55.0);
    private static readonly Fraction CirqueFullElevMeters = Fraction.Of(115.0);
    private static readonly Fraction CirqueFadeStartElevMeters = Fraction.Of(165.0);
    private static readonly Fraction CirqueMaxElevMeters = Fraction.Of(235.0);
    private static readonly Fraction CirqueDepthMeters = Fraction.Of(15.0);

    // Alpine strata, low granite outcrops, high-alpine spires/couloirs, and surface thresholds.
    private static readonly Fraction AlpineCragMinElevMeters = Fraction.Of(68.0);
    private static readonly Fraction AlpineCragFullElevMeters = Fraction.Of(132.0);
    private static readonly Fraction LowOutcropMinElevMeters = Fraction.Of(8.5);
    private static readonly Fraction LowOutcropFullElevMeters = Fraction.Of(16.0);
    private static readonly Fraction LowOutcropMaxElevMeters = Fraction.Of(108.0);
    private static readonly Fraction HighAlpineCragMinElevMeters = Fraction.Of(110.0);
    private static readonly Fraction HighAlpineCragFullElevMeters = Fraction.Of(195.0);
    private static readonly Fraction StrataWarpAmpMeters = Fraction.Of(18.0);
    private static readonly Fraction MajorStrataSpacingMeters = Fraction.Of(16.0);
    private static readonly Fraction MajorStrataAmpMeters = Fraction.Of(2.4);
    private static readonly Fraction MinorStrataSpacingMeters = Fraction.Of(6.0);
    private static readonly Fraction MinorStrataAmpMeters = Fraction.Of(1.1);
    private static readonly Fraction LowLedgeSpacingMeters = Fraction.Of(5.8);
    private static readonly Fraction LowLedgeAmpMeters = Fraction.Of(1.45);
    private static readonly Fraction SpirePrimaryAmpMeters = Fraction.Of(24.0);
    private static readonly Fraction SpireSecondaryAmpMeters = Fraction.Of(6.5);
    private static readonly Fraction CouloirDepthMeters = Fraction.Of(8.0);
    private static readonly Fraction HighCragOffsetMeters = Fraction.Of(4.0);
    private static readonly Fraction TrailMinAboveWaterMeters = Fraction.Of(2.4);
    private static readonly Fraction TrailMaxElevMeters = Fraction.Of(115.0);
    private static readonly Fraction TrailMaxSlopePct = Fraction.Of(16.5);
    private static readonly Fraction TrailMaxLocalSlopePct = Fraction.Of(18.0);
    private static readonly Meter FFluvialClearanceMaxCarveMeters = Meter.Create(0.05);
    private static readonly Fraction FFluvialClearanceMaxWetnessFrac = Fraction.Of(0.25);
    private static readonly Fraction FFluvialClearanceWidthMult = Fraction.Of(1.45);
    private static readonly Fraction SnowLineBaseElevMeters = Fraction.Of(205.0);
    private static readonly Fraction SnowLineNorthDropMeters = Fraction.Of(28.0);
    private static readonly Fraction SnowLineNoiseAmpMeters = Fraction.Of(14.0);
    private static readonly Fraction SnowMaxSlopePct = Fraction.Of(24.0);
    private static readonly Fraction SnowMaxLocalSlopePct = Fraction.Of(28.0);
    private static readonly Fraction BedrockMinElevMeters = Fraction.Of(175.0);
    private static readonly Fraction TalusMinElevMeters = Fraction.Of(125.0);
    private static readonly Meter LegacyValleyDatumAslMeters = Meter.Create(2820.0);
    private static readonly Meter TrueRockiesWetGravelMinAslMeters = Meter.Create(2950.0);
    private static readonly Meter TrueRockiesAlpineBlendLowAslMeters = Meter.Create(3150.0);
    private static readonly Meter TrueRockiesAlpineFineLowAslMeters = Meter.Create(3250.0);
    private static readonly Meter TrueRockiesLowScreeMaxAslMeters = Meter.Create(3150.0);
    private static readonly Meter TrueRockiesHighRockStepAslMeters = Meter.Create(3350.0);
    private static readonly Meter TrueRockiesAlpineBlendHighAslMeters = Meter.Create(3550.0);
    private static readonly Fraction F28 = Fraction.Of(28.0);
    private static readonly Fraction F30 = Fraction.Of(30.0);
    private static readonly Fraction F38 = Fraction.Of(38.0);
    private static readonly Fraction F52 = Fraction.Of(52.0);
    private static readonly Fraction F68 = Fraction.Of(68.0);
    private static readonly Fraction F72 = Fraction.Of(72.0);
    private static readonly Meter TrueRockiesTrailMaxAslMeters = Meter.Create(3320.0);
    private static readonly Meter TrueRockiesTalusMinAslMeters = Meter.Create(3420.0);
    private static readonly Meter TrueRockiesRegolithFadeStartAslMeters = Meter.Create(3520.0);
    private static readonly Meter TrueRockiesBedrockMinAslMeters = Meter.Create(3580.0);
    private static readonly Meter TrueRockiesRegolithFadeEndAslMeters = Meter.Create(3720.0);
    private static readonly Meter TrueRockiesSnowLineBaseAslMeters = Meter.Create(3820.0);
    private static readonly Meter TrueRockiesSnowLineNorthDropAslMeters = Meter.Create(120.0);
    private static readonly Fraction TrueRockiesSnowLineNoiseAmpMeters = Fraction.Of(50.0);
    private static readonly Fraction MudMaxAboveWaterMeters = Fraction.Of(1.2);
    private static readonly Fraction SandMaxAboveWaterMeters = Fraction.Of(1.5);
    private static readonly Fraction MinElevationMeters = Fraction.Of(0.5);
    private static readonly Fraction GradientCoarseStepMeters = Fraction.Of(4.0);
    private static readonly Fraction GradientFineStepMeters = Fraction.Of(1.5);
    private static readonly Fraction GradeSampleStepMeters = Fraction.One;
    private static readonly Fraction MaxReportedGradePct = Fraction.Of(65.0);

    private static readonly Fraction F0_00018 = Fraction.Of(0.00018);
    private static readonly Fraction F0_0024 = Fraction.Of(0.0024);
    private static readonly Fraction F0_0026 = Fraction.Of(0.0026);
    private static readonly Fraction F0_0035 = Fraction.Of(0.0035);
    private static readonly Fraction F0_0042 = Fraction.Of(0.0042);
    private static readonly Fraction F0_0062 = Fraction.Of(0.0062);
    private static readonly Fraction F0_0075 = Fraction.Of(0.0075);
    private static readonly Fraction F0_008 = Fraction.Of(0.008);
    private static readonly Fraction F0_0085 = Fraction.Of(0.0085);
    private static readonly Fraction F0_010 = Fraction.Of(0.010);
    private static readonly Fraction F0_012 = Fraction.Of(0.012);
    private static readonly Fraction F0_015 = Fraction.Of(0.015);
    private static readonly Fraction F0_016 = Fraction.Of(0.016);
    private static readonly Fraction F0_018 = Fraction.Of(0.018);
    private static readonly Fraction F0_0185 = Fraction.Of(0.0185);
    private static readonly Fraction F0_02 = Fraction.Of(0.02);
    private static readonly Fraction F0_022 = Fraction.Of(0.022);
    private static readonly Fraction F0_028 = Fraction.Of(0.028);
    private static readonly Fraction F0_046 = Fraction.Of(0.046);
    private static readonly Fraction F0_05 = Fraction.Of(0.05);
    private static readonly Fraction F0_052 = Fraction.Of(0.052);
    private static readonly Fraction F0_06 = Fraction.Of(0.06);
    private static readonly Fraction F0_08 = Fraction.Of(0.08);
    private static readonly Fraction F0_095 = Fraction.Of(0.095);
    private static readonly Fraction F0_10 = Fraction.Of(0.10);
    private static readonly Fraction F0_110 = Fraction.Of(0.110);
    private static readonly Fraction F0_125 = Fraction.Of(0.125);
    private static readonly Fraction F0_13 = Fraction.Of(0.13);
    private static readonly Fraction F0_14 = Fraction.Of(0.14);
    private static readonly Fraction F0_15 = Fraction.Of(0.15);
    private static readonly Fraction F0_18 = Fraction.Of(0.18);
    private static readonly Fraction F0_20 = Fraction.Of(0.20);
    private static readonly Fraction F0_22 = Fraction.Of(0.22);
    private static readonly Fraction F0_24 = Fraction.Of(0.24);
    private static readonly Fraction F0_25 = Fraction.Of(0.25);
    private static readonly Fraction F0_28 = Fraction.Of(0.28);
    private static readonly Fraction F0_31 = Fraction.Of(0.31);
    private static readonly Fraction F0_32 = Fraction.Of(0.32);
    private static readonly Fraction F0_34 = Fraction.Of(0.34);
    private static readonly Fraction F0_35 = Fraction.Of(0.35);
    private static readonly Fraction F0_38 = Fraction.Of(0.38);
    private static readonly Fraction F0_44 = Fraction.Of(0.44);
    private static readonly Fraction F0_45 = Fraction.Of(0.45);
    private static readonly Fraction F0_46 = Fraction.Of(0.46);
    private static readonly Fraction F0_5 = Fraction.Of(0.5);
    private static readonly Fraction F0_52 = Fraction.Of(0.52);
    private static readonly Fraction F0_54 = Fraction.Of(0.54);
    private static readonly Fraction F0_55 = Fraction.Of(0.55);
    private static readonly Fraction F0_60 = Fraction.Of(0.60);
    private static readonly Fraction F0_62 = Fraction.Of(0.62);
    private static readonly Fraction F0_65 = Fraction.Of(0.65);
    private static readonly Fraction F0_66 = Fraction.Of(0.66);
    private static readonly Fraction F0_68 = Fraction.Of(0.68);
    private static readonly Fraction F0_72 = Fraction.Of(0.72);
    private static readonly Fraction F0_78 = Fraction.Of(0.78);
    private static readonly Fraction F0_82 = Fraction.Of(0.82);
    private static readonly Fraction F0_84 = Fraction.Of(0.84);
    private static readonly Fraction F0_86 = Fraction.Of(0.86);
    private static readonly Fraction F0_88 = Fraction.Of(0.88);
    private static readonly Fraction F0_90 = Fraction.Of(0.90);
    private static readonly Fraction F1_1 = Fraction.Of(1.1);
    private static readonly Fraction F1_15 = Fraction.Of(1.15);
    private static readonly Fraction F1_2 = Fraction.Of(1.2);
    private static readonly Fraction F1_25 = Fraction.Of(1.25);
    private static readonly Fraction F1_5 = Fraction.Of(1.5);
    private static readonly Fraction F1_7 = Fraction.Of(1.7);
    private static readonly Fraction F1_8 = Fraction.Of(1.8);
    private static readonly Fraction F1_9 = Fraction.Of(1.9);
    private static readonly Fraction F2 = Fraction.Of(2.0);
    private static readonly Fraction F2_03 = Fraction.Of(2.03);
    private static readonly Fraction F2_4 = Fraction.Of(2.4);
    private static readonly Fraction F2_8 = Fraction.Of(2.8);
    private static readonly Fraction F3 = Fraction.Of(3.0);
    private static readonly Fraction F3_1 = Fraction.Of(3.1);
    private static readonly Fraction F3_3 = Fraction.Of(3.3);
    private static readonly Fraction F3_4 = Fraction.Of(3.4);
    private static readonly Fraction F4_2 = Fraction.Of(4.2);
    private static readonly Fraction F4_3 = Fraction.Of(4.3);
    private static readonly Fraction F4_7 = Fraction.Of(4.7);
    private static readonly Fraction F5_7 = Fraction.Of(5.7);
    private static readonly Fraction F5_9 = Fraction.Of(5.9);
    private static readonly Fraction F6 = Fraction.Of(6.0);
    private static readonly Fraction F6_1 = Fraction.Of(6.1);
    private static readonly Fraction F6_3 = Fraction.Of(6.3);
    private static readonly Fraction F6_7 = Fraction.Of(6.7);
    private static readonly Fraction F7_1 = Fraction.Of(7.1);
    private static readonly Fraction F8_2 = Fraction.Of(8.2);
    private static readonly Fraction F9 = Fraction.Of(9.0);
    private static readonly Fraction F9_1 = Fraction.Of(9.1);
    private static readonly Fraction F9_8 = Fraction.Of(9.8);
    private static readonly Fraction F10 = Fraction.Of(10.0);
    private static readonly Fraction F11_2 = Fraction.Of(11.2);
    private static readonly Fraction F11_4 = Fraction.Of(11.4);
    private static readonly Fraction F11_7 = Fraction.Of(11.7);
    private static readonly Fraction F14 = Fraction.Of(14.0);
    private static readonly Fraction F15 = Fraction.Of(15.0);
    private static readonly Fraction F16 = Fraction.Of(16.0);
    private static readonly Fraction F19_3 = Fraction.Of(19.3);
    private static readonly Fraction F22_5 = Fraction.Of(22.5);
    private static readonly Fraction F23 = Fraction.Of(23.0);
    private static readonly Fraction F25 = Fraction.Of(25.0);
    private static readonly Fraction F29 = Fraction.Of(29.0);
    private static readonly Fraction F32 = Fraction.Of(32.0);
    private static readonly Fraction F34 = Fraction.Of(34.0);
    private static readonly Fraction F36 = Fraction.Of(36.0);
    private static readonly Fraction F46 = Fraction.Of(46.0);
    private static readonly Fraction F50 = Fraction.Of(50.0);
    private static readonly Fraction F67_5 = Fraction.Of(67.5);
    private static readonly Fraction F70 = Fraction.Of(70.0);
    private static readonly Fraction F75 = Fraction.Of(75.0);
    private static readonly Fraction F90 = Fraction.Of(90.0);
    private static readonly Fraction F95 = Fraction.Of(95.0);
    private static readonly Fraction F100 = Fraction.Of(100.0);
    private static readonly Fraction F120 = Fraction.Of(120.0);
    private static readonly Fraction F112_5 = Fraction.Of(112.5);
    private static readonly Fraction F157_5 = Fraction.Of(157.5);
    private static readonly Fraction F202_5 = Fraction.Of(202.5);
    private static readonly Fraction F247_5 = Fraction.Of(247.5);
    private static readonly Fraction F292_5 = Fraction.Of(292.5);
    private static readonly Fraction F337_5 = Fraction.Of(337.5);
    private static readonly Fraction F360 = Fraction.Of(360.0);
    private static readonly Fraction F500 = Fraction.Of(500.0);
    private static readonly Fraction F1100 = Fraction.Of(1100.0);
    private static readonly Fraction F1800 = Fraction.Of(1800.0);
    private static readonly Fraction F3600 = Fraction.Of(3600.0);
    private static readonly Fraction F5500 = Fraction.Of(5500.0);
    private static readonly Fraction F9000 = Fraction.Of(9000.0);
    private static readonly Fraction FRadToDeg = Fraction.Of(180.0 / Math.PI);
    private static readonly Fraction F1e_6 = Fraction.Of(1e-6);
    private static readonly Fraction FMaxElev = Fraction.Of(1e9);
    private static readonly Fraction FCrestSmooth = Fraction.Of(0.015);
    private static readonly Fraction FCrestSmoothSqrt = Fraction.Of(Math.Sqrt(0.015));
    private static readonly Fraction FCrestInvDenom = Fraction.Of(1.0 / (1.0 - Math.Sqrt(0.015)));
    private static readonly Fraction FFbm2W0 = Fraction.Of(2.0 / 3.0);
    private static readonly Fraction FFbm2W1 = Fraction.Of(1.0 / 3.0);
    private const double HashScaleDouble = 1.0 / (1UL << 53);

    /// <summary>Elevation of valley drainage water tables, in metres.</summary>
    public Meter WaterLevelMeters { get; }

    /// <summary>World seed governing all geological noise and surface patterns.</summary>
    public int Seed { get; }

    /// <summary>Canonical 64-bit unsigned world seed shared across hydrology, weather, and ecohydrology.</summary>
    public ulong WorldSeed => unchecked((ulong)(uint)Seed);

    /// <summary>Macro topography layout (repeating massifs or 1:1 Voronoi Colorado Rockies).</summary>
    public TerrainTopographyProfile TopographyProfile { get; }

    /// <summary>Reference sea-level datum (m ASL) corresponding to local ground Y = 0 m.</summary>
    public Meter ValleyDatumAslMeters { get; }

    /// <summary>True when using 1:1 Colorado Rockies relief from <see cref="VoronoiRockiesTerrain"/> (zero vertical compression).</summary>
    public bool IsTrueScaleRockies { get; }

    /// <summary>Infinite-world Delaunay/Voronoi 1:1 Rockies terrain engine when <see cref="IsTrueScaleRockies"/> is true, or null for legacy RepeatingMassifs.</summary>
    public VoronoiRockiesTerrain? VoronoiTerrain { get; }

    /// <summary>Front Range structural geology, regolith thickness, and buried lag-boulder catalog.</summary>
    public RockiesGeologyField Geology { get; }

    /// <summary>Lazy uphill edge-connected 1 km macro watershed solver coupled to geology.</summary>
    public MacroWatershedGrid MacroWatershed { get; }

    /// <summary>Lazy macro-tile hydrology solver coupled directly to this terrain's geology.</summary>
    public HydrologyField Hydrology { get; }

    /// <summary>3-tier two-layer (regolith + bedrock) fluvial erosion-to-equilibrium solver.</summary>
    public LocalFluvialErosionField LocalFluvialErosion { get; }

    /// <summary>Sparse active-block 2D shallow-water solver coupled to <see cref="Hydrology"/> for local obstacles and bed edits.</summary>
    public DynamicWaterField DynamicWater { get; }

    /// <summary>Shared Front Range weather model (attached by <see cref="TerrainWorld"/> / <see cref="DynamicWater"/> or lazily created from <see cref="Seed"/>).</summary>
    public RockiesWeatherModel Weather
    {
        get
        {
            RockiesWeatherModel? w = _attachedWeather;
            if (w is not null)
                return w;
            lock (_couplingLock)
            {
                return _attachedWeather ??= new RockiesWeatherModel(Seed);
            }
        }
    }

    /// <summary>True once <see cref="WatershedHistory"/> has been lazily instantiated.</summary>
    public bool IsWatershedHistoryInitialized => _watershedHistory is not null;

    /// <summary>
    /// Tier-1 Unified Multi-Rate Watershed History Engine coupled directly to <see cref="MacroWatershed"/>,
    /// <see cref="Weather"/>, and <see cref="Ecohydrology"/> from the single shared <see cref="WorldSeed"/>.
    /// </summary>
    public WatershedHydrologyHistory WatershedHistory
    {
        get
        {
            WatershedHydrologyHistory? h = _watershedHistory;
            if (h is not null)
                return h;
            lock (_couplingLock)
            {
                if (_watershedHistory is null)
                {
                    RockiesWeatherModel weather = _attachedWeather ??= new RockiesWeatherModel(Seed);
                    _watershedWeatherResetRevision = weather.ResetRevision;
                    var history = new WatershedHydrologyHistory(
                        weather,
                        vegetationProvider: SampleCoupledVegetationForWatershed);
                    history.OnPartitionMidnightTick = OnWatershedPartitionMidnight;
                    history.OnPartitionReset = OnWatershedPartitionReset;
                    _watershedHistory = history;
                }
                return _watershedHistory;
            }
        }
    }

    /// <summary>
    /// Tier-1 64 m cell-owned history-grown vegetation and two-way ecohydrology engine
    /// seeded from the single shared <see cref="WorldSeed"/>.
    /// </summary>
    public EcohydrologyField Ecohydrology
    {
        get
        {
            EcohydrologyField? eco = _ecohydrology;
            if (eco is not null)
                return eco;
            lock (_couplingLock)
            {
                if (_ecohydrology is null)
                {
                    RockiesWeatherModel weather = _attachedWeather ??= new RockiesWeatherModel(Seed);
                    (WorldTimeSeconds wyStart, EcoMetTickSampler metSampler) = CreateEcoWeatherAnchor(weather);
                    _ecohydrology = new EcohydrologyField(
                        WorldSeed,
                        SampleEcoSiteCondition,
                        waterYearStartWorldTime: wyStart,
                        metSampler: metSampler,
                        stemPlacementFilter: IsEcoStemSiteClear);
                    _ecohydrology.SetAuthoritativeDailyHydrologyProvider(TrySampleAuthoritativeDailyHydrology);
                    if (_unified2mHydrology is { } unified)
                        BindUnified2mProvidersToEcohydrology(_ecohydrology, unified);
                }
                return _ecohydrology;
            }
        }
    }

    /// <summary>
    /// Optional authoritative 2 m full-watershed hydrology source (C# <see cref="UnifiedWatershedSolver"/>
    /// or Godot GPU readback) overriding coarse 64 m hydrology queries wherever covered.
    /// </summary>
    public IUnified2mHydrologySource? Unified2mHydrology => Volatile.Read(ref _unified2mHydrology);

    /// <summary>
    /// Attaches or detaches the authoritative 2 m unified full-watershed hydrology source,
    /// automatically wiring/clearing <see cref="EcohydrologyField.SetLocal2mSoilSaturationProvider"/>
    /// and <see cref="EcohydrologyField.SetClimateSummary2mProvider"/>.
    /// Passing <c>null</c> restores full fallback to <see cref="WatershedHistory"/> and <see cref="Ecohydrology"/>.
    /// </summary>
    public void AttachUnified2mHydrology(IUnified2mHydrologySource? source)
    {
        lock (_couplingLock)
        {
            Volatile.Write(ref _unified2mHydrology, source);
            if (_ecohydrology is { } eco)
                BindUnified2mProvidersToEcohydrology(eco, source);
        }
        Interlocked.Increment(ref _unified2mHydrologyRevision);
    }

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

    /// <summary>Monotonic revision incremented whenever watershed reach/pond stages, 2 m hydrology attachments/deltas, or dynamic water surface state changes.</summary>
    public int WaterStageRevision => (_watershedHistory?.WaterStageRevision ?? 0) + DynamicWater.SurfaceStateRevision + Volatile.Read(ref _unified2mHydrologyRevision);

    /// <summary>Monotonic revision incremented whenever any 64 m ecohydrology cell adds, recruits, or fells features.</summary>
    public int CellFeatureRevision => _ecohydrology?.GlobalCellFeatureRevision ?? 0;

    private readonly object _couplingLock = new();
    private RockiesWeatherModel? _attachedWeather;
    private WatershedHydrologyHistory? _watershedHistory;
    private EcohydrologyField? _ecohydrology;
    private IUnified2mHydrologySource? _unified2mHydrology;
    private int _unified2mHydrologyRevision;
    private HydrologyField? _rawEcoStreamHydrology;
    private WatershedTickWeatherFrameBuilder? _baselineAutoFrameBuilder;
    private int _baselineAutoResetRevision = -1;
    private readonly Dictionary<(MacroCellCoord Macro, int PartitionId), Dictionary<long, PartitionDailyHydroSnapshot>> _dailyPartitionHydroHistory = new();
    private readonly object _dailyHydroHistoryLock = new();
    private const int MaxRetainedDailyHydroDays = 3650;
    private readonly ConcurrentDictionary<(int SubX, int SubZ), EquilibriumCanopyProfile> _equilibriumCanopyCache = new();
    private readonly ConcurrentDictionary<(int SubX, int SubZ), byte> _playerFelledSubCells = new();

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

    private readonly struct PartitionDailyHydroSnapshot
    {
        public readonly Fraction[] SoilSat;
        public readonly Meter[] SnowSwe;
        public readonly WorldSeconds[] DaysSinceRain;

        public PartitionDailyHydroSnapshot(Fraction[] soilSat, Meter[] snowSwe, WorldSeconds[] daysSinceRain)
        {
            SoilSat = soilSat;
            SnowSwe = snowSwe;
            DaysSinceRain = daysSinceRain;
        }
    }

    private int _watershedWeatherResetRevision = -1;
    private readonly Dictionary<MacroCellCoord, int> _registeredMacroCarvedCounts = new();
    private readonly List<CrossMacroExitRecord> _crossMacroExits = new();
    private readonly Dictionary<(int SubX, int SubZ), (Meter SillDeltaMeters, AreaM2 DamGapAreaM2)> _playerHydraulicStamps = new();
    private readonly ConcurrentDictionary<MacroCellCoord, MacroCellHydrologyReadSnapshot> _macroHydroReadCache = new();

    private sealed class MacroCellHydrologyReadSnapshot
    {
        public readonly int GlobalHistoryStageRevision;
        public readonly int CellWaterStageRevision;
        public readonly long StateStamp;
        public readonly bool[] IsInitialized;
        public readonly Fraction[] SoilSaturationFrac;
        public readonly Meter[] SnowSweMeters;
        public readonly Fraction[] FlowScaleFrac;
        public readonly Fraction[] MacroDischargeM3PerSec;
        public readonly Meter[] PondStageMeters;
        public readonly bool[] HasLocalPond;
        public readonly Meter[] LocalPondStageMeters;
        public readonly bool[] IsLocalPlayerImpoundment;

        public MacroCellHydrologyReadSnapshot(
            int globalHistoryStageRevision,
            int cellWaterStageRevision,
            long stateStamp,
            bool[] isInitialized,
            Fraction[] soilSaturationFrac,
            Meter[] snowSweMeters,
            Fraction[] flowScaleFrac,
            Fraction[] macroDischargeM3PerSec,
            Meter[] pondStageMeters,
            bool[] hasLocalPond,
            Meter[] localPondStageMeters,
            bool[] isLocalPlayerImpoundment)
        {
            GlobalHistoryStageRevision = globalHistoryStageRevision;
            CellWaterStageRevision = cellWaterStageRevision;
            StateStamp = stateStamp;
            IsInitialized = isInitialized;
            SoilSaturationFrac = soilSaturationFrac;
            SnowSweMeters = snowSweMeters;
            FlowScaleFrac = flowScaleFrac;
            MacroDischargeM3PerSec = macroDischargeM3PerSec;
            PondStageMeters = pondStageMeters;
            HasLocalPond = hasLocalPond;
            LocalPondStageMeters = localPondStageMeters;
            IsLocalPlayerImpoundment = isLocalPlayerImpoundment;
        }
    }

    private static long ComputeMacroCellStateStampLocked(MacroCellHydrologyState cell)
    {
        long stamp = ((long)cell.WaterStageRevision << 20) ^ ((long)cell.PartitionCount << 12);
        int partCount = cell.PartitionCount;
        for (int p = 0; p < partCount; p++)
        {
            if (cell.IsPartitionInitialized(p))
            {
                long ticks = cell.GetPartitionLastUpdatedTime(p).Seconds().FloorToLong();
                stamp = unchecked(stamp * 1099511628211L ^ (ticks + p * 31L + 1L));
            }
        }
        return stamp;
    }

    private MacroCellHydrologyReadSnapshot BuildMacroCellReadSnapshotLocked(
        MacroCellHydrologyState cell,
        int globalHistoryStageRevision,
        long stateStamp)
    {
        const int count = MacroCellHydrologyState.SubCount;
        var isInit = new bool[count];
        var soilSat = new Fraction[count];
        var snowSwe = new Meter[count];
        var flowScale = new Fraction[count];
        var macroDischarge = new Fraction[count];
        var pondStage = new Meter[count];
        var hasLocalPond = new bool[count];
        var localPondStage = new Meter[count];
        var isLocalImpound = new bool[count];

        int partCount = cell.PartitionCount;
        var partUpstreamSubs = new int[partCount];
        var partExitQ = new DischargeM3PerSec[partCount];
        var partPrimaryPondStage = new Meter[partCount];
        var partMeanSwe = new Meter[partCount];
        for (int p = 0; p < partCount; p++)
        {
            partUpstreamSubs[p] = CountUpstreamPartitionSubCells(cell, p);
            partExitQ[p] = cell.GetPartitionPrimaryExitDischarge(p);
            partPrimaryPondStage[p] = cell.GetPartitionPrimaryPondStageMeters(p);
            partMeanSwe[p] = cell.GetPartitionMeanSweMeters(p);
        }

        // Reference Colorado Front Range mean annual runoff yield (~426 mm/yr = 1.35e-8 m/s).
        Fraction refMeanRunoffMps = Fraction.Of(1.35e-8);
        Fraction minQRef = Fraction.Of(0.002);
        Fraction minFlowScale = Fraction.Of(0.20);
        Fraction maxFlowScale = Fraction.Of(2.50);
        Fraction subAreaM2 = WatershedHistoryConstants.SubCellAreaM2.SquareMeters();
        int sub0X = cell.Sub0WorldX;
        int sub0Z = cell.Sub0WorldZ;
        const int axis = MacroCellHydrologyState.SubAxis;

        for (int localIdx = 0; localIdx < count; localIdx++)
        {
            int wsx = sub0X + (localIdx % axis);
            int wsz = sub0Z + (localIdx / axis);
            macroDischarge[localIdx] = MacroWatershed.IsSubCellCarved(wsx, wsz)
                ? MacroWatershed.GetSubCellDischarge(wsx, wsz).CubicMetersPerSec()
                : Fraction.Zero;

            int partId = cell.SubToPartitionId[localIdx];
            int pondIdx = cell.SubToPondIndex[localIdx];
            pondStage[localIdx] = (pondIdx >= 0 && pondIdx < cell.Ponds.Length)
                ? cell.Ponds[pondIdx].StageMeters
                : ((uint)partId < (uint)partCount ? partPrimaryPondStage[partId] : Meter.Zero);

            bool subInit = cell.IsSubCellInitialized[localIdx];
            isInit[localIdx] = subInit;
            if (!subInit)
            {
                flowScale[localIdx] = Fraction.One;
                continue;
            }

            soilSat[localIdx] = cell.SampleSoilSaturationFracByLocalIdx(localIdx);
            snowSwe[localIdx] = cell.IsPondSubCell[localIdx]
                ? ((uint)partId < (uint)partCount ? partMeanSwe[partId] : Meter.Zero)
                : cell.SnowSweMeters[localIdx];

            DischargeM3PerSec liveQ = (uint)partId < (uint)partCount ? partExitQ[partId] : DischargeM3PerSec.Zero;
            if (cell.TryGetSubCellPondSpillQ(localIdx, out DischargeM3PerSec pondSpillQ) && pondSpillQ > liveQ)
                liveQ = pondSpillQ;

            int upstreamSubs = (uint)partId < (uint)partCount ? partUpstreamSubs[partId] : 1;
            Fraction qRef = Fraction.Max(minQRef, Fraction.Of(upstreamSubs) * subAreaM2 * refMeanRunoffMps);
            flowScale[localIdx] = (liveQ.CubicMetersPerSec() / qRef).LimitTo(minFlowScale, maxFlowScale);

            if (cell.TryGetLocalPondStageMeters(localIdx, out Meter lpStage, out bool lpImpound))
            {
                hasLocalPond[localIdx] = true;
                localPondStage[localIdx] = lpStage;
                isLocalImpound[localIdx] = lpImpound;
            }
        }

        return new MacroCellHydrologyReadSnapshot(
            globalHistoryStageRevision,
            cell.WaterStageRevision,
            stateStamp,
            isInit,
            soilSat,
            snowSwe,
            flowScale,
            macroDischarge,
            pondStage,
            hasLocalPond,
            localPondStage,
            isLocalImpound);
    }

    private void RefreshMacroReadSnapshotsLocked(WatershedHydrologyHistory history)
    {
        int globalRev = history.WaterStageRevision;
        IReadOnlyList<MacroCellHydrologyState> cells = history.AllCells;
        for (int i = 0; i < cells.Count; i++)
        {
            MacroCellHydrologyState cell = cells[i];
            long stamp = ComputeMacroCellStateStampLocked(cell);
            if (_macroHydroReadCache.TryGetValue(cell.Coord, out MacroCellHydrologyReadSnapshot? existing)
                && existing.StateStamp == stamp
                && existing.GlobalHistoryStageRevision == globalRev)
                continue;
            _macroHydroReadCache[cell.Coord] = BuildMacroCellReadSnapshotLocked(cell, globalRev, stamp);
        }
    }

    private bool TryGetMacroReadSnapshot(
        WatershedHydrologyHistory history,
        MacroCellCoord macroCoord,
        out MacroCellHydrologyReadSnapshot? snapshot)
    {
        int globalRev = history.WaterStageRevision;
        if (_macroHydroReadCache.TryGetValue(macroCoord, out snapshot)
            && snapshot.GlobalHistoryStageRevision == globalRev)
            return true;

        // Non-blocking try-lock: single-threaded callers & tests refresh immediately; live main/water
        // threads never block behind a background cell catch-up holding _couplingLock.
        if (Monitor.TryEnter(_couplingLock))
        {
            try
            {
                if (history.TryGetCell(macroCoord, out MacroCellHydrologyState? cell) && cell is not null)
                {
                    long stamp = ComputeMacroCellStateStampLocked(cell);
                    int curGlobalRev = history.WaterStageRevision;
                    if (_macroHydroReadCache.TryGetValue(macroCoord, out MacroCellHydrologyReadSnapshot? cur)
                        && cur.StateStamp == stamp
                        && cur.GlobalHistoryStageRevision == curGlobalRev)
                    {
                        snapshot = cur;
                        return true;
                    }
                    MacroCellHydrologyReadSnapshot built = BuildMacroCellReadSnapshotLocked(cell, curGlobalRev, stamp);
                    _macroHydroReadCache[macroCoord] = built;
                    snapshot = built;
                    return true;
                }
                snapshot = null;
                return false;
            }
            finally
            {
                Monitor.Exit(_couplingLock);
            }
        }

        // Another thread is mid-update: serve the most recent valid cached snapshot without blocking.
        return snapshot is not null;
    }

    /// <summary>
    /// Returns the local owning macro-cell water stage revision for the 64 m sub-cell
    /// (<paramref name="subX"/>, <paramref name="subZ"/>) lock-free in O(1), so streaming
    /// cells only rebuild when their own basin stage shifts rather than on distant updates.
    /// </summary>
    public int GetSubCellWaterStageRevision(int subX, int subZ)
    {
        WatershedHydrologyHistory? history = _watershedHistory;
        if (history is null)
            return 0;

        var subCoord = new SubCellCoord(subX, subZ);
        return TryGetMacroReadSnapshot(history, subCoord.MacroCell, out MacroCellHydrologyReadSnapshot? snap)
            && snap is not null
            ? snap.CellWaterStageRevision
            : 0;
    }

    private readonly struct CrossMacroExitRecord
    {
        public readonly MacroCellCoord SourceMacro;
        public readonly int SourcePartitionId;
        public readonly int SourceExitSubLocalIdx;
        public readonly MacroCellCoord TargetMacro;
        public readonly int TargetLocalIdx;

        public CrossMacroExitRecord(
            MacroCellCoord sourceMacro,
            int sourcePartitionId,
            int sourceExitSubLocalIdx,
            MacroCellCoord targetMacro,
            int targetLocalIdx)
        {
            SourceMacro = sourceMacro;
            SourcePartitionId = sourcePartitionId;
            SourceExitSubLocalIdx = sourceExitSubLocalIdx;
            TargetMacro = targetMacro;
            TargetLocalIdx = targetLocalIdx;
        }
    }

    private readonly Fraction _waterLevelM;
    private readonly int _seedWarpX;
    private readonly int _seedWarpZ;
    private readonly int _seedRidge;
    private readonly int _seedValley;
    private readonly int _seedDetail;
    private readonly int _seedMoisture;
    private readonly int _seedTrail;

    public TerrainField(
        int Seed = 20260412,
        TerrainTopographyProfile topographyProfile = TerrainTopographyProfile.RepeatingMassifs)
    {
        this.Seed = Seed;
        TopographyProfile = topographyProfile;
        if (topographyProfile == TerrainTopographyProfile.ContinentalDivideSpine)
        {
            VoronoiTerrain = new VoronoiRockiesTerrain(Seed, VoronoiRockiesTerrain.DefaultValleyDatumAslMeters);
            ValleyDatumAslMeters = VoronoiTerrain.ValleyDatumAslMeters;
            IsTrueScaleRockies = true;
            _waterLevelM = Fraction.Zero;
            WaterLevelMeters = Meter.Zero;
        }
        else
        {
            VoronoiTerrain = null;
            ValleyDatumAslMeters = LegacyValleyDatumAslMeters;
            IsTrueScaleRockies = false;
            _waterLevelM = WaterTableElevMeters;
            WaterLevelMeters = Meter.Meters(_waterLevelM);
        }
        _seedWarpX = MixSeed(Seed, 11);
        _seedWarpZ = MixSeed(Seed, 29);
        _seedRidge = MixSeed(Seed, 71);
        _seedValley = MixSeed(Seed, 103);
        _seedDetail = MixSeed(Seed, 139);
        _seedMoisture = MixSeed(Seed, 173);
        _seedTrail = MixSeed(Seed, 211);
        Geology = new RockiesGeologyField(
            Seed,
            SampleStaticElevationMeters,
            valleyDatumAslMeters: IsTrueScaleRockies ? ValleyDatumAslMeters : null);
        MacroWatershed = new MacroWatershedGrid(
            RawElevationAt,
            Geology,
            bounds: null,
            sampleEffectiveAslMeters: (xM, zM) => Geology.SampleEffectiveAslMeters(RawElevationAt(xM, zM)),
            geologicCarveTotalYears: IsTrueScaleRockies ? 0f : 10_000f);
        Hydrology = new HydrologyField(this);
        LocalFluvialErosion = new LocalFluvialErosionField(this);
        DynamicWater = new DynamicWaterField(this, Geology, MacroWatershed);
    }

    /// <summary>Ground height above datum at horizontal coordinates (X, Z), including carved stream channels.</summary>
    public Meter ElevationAt(Meter XMeters, Meter ZMeters)
        => Meter.Meters(SampleHeight(XMeters.Meters(), ZMeters.Meters()));

    /// <summary>Uncarved geological elevation before hydrology channel carving.</summary>
    public Meter RawElevationAt(Meter XMeters, Meter ZMeters)
        => Meter.Meters(SampleRawHeight(XMeters.Meters(), ZMeters.Meters()));

    /// <summary>
    /// Fast macro-carved elevation (RawElevationAt + MacroWatershed carve offset) without invoking
    /// fine 2 m <see cref="LocalFluvialErosion"/> or 24 m <see cref="Hydrology"/> tiles; intended for
    /// distant far-horizon meshes (0.3–3.8 km) and far impostor placement.
    /// </summary>
    public Meter SampleMacroElevationMeters(Meter xMeters, Meter zMeters)
        => SampleMacroCarvedRawElevationMeters(xMeters, zMeters);

    /// <summary>
    /// Fast macro-horizon surface classification using raw elevation + macro carve offset and raw
    /// gradients (zero <see cref="LocalFluvialErosion"/> or <see cref="Hydrology"/> tile builds).
    /// </summary>
    public string SampleMacroSurfaceAt(Meter xMeters, Meter zMeters)
    {
        Fraction x = xMeters.Meters();
        Fraction z = zMeters.Meters();
        Meter elevM = SampleMacroCarvedRawElevationMeters(xMeters, zMeters);
        Fraction h = elevM.Meters();
        Fraction distFromChannel = Fraction.Zero;
        if (!IsTrueScaleRockies)
        {
            (Fraction wx, Fraction wz) = DomainWarp(x, z);
            distFromChannel = SampleChannelDistance(wx, wz);
        }
        (Fraction dhdx, Fraction dhdz) = SampleRawGradient(x, z, GradientCoarseStepMeters);
        Fraction slope = (dhdx * dhdx + dhdz * dhdz).Sqrt();
        Fraction slopePct = slope * F100;
        Fraction northFacing = slope > F0_02 ? dhdz / slope : Fraction.Zero;
        WaterSample dry = WaterSample.Dry(elevM);
        return ClassifySurface(xMeters, zMeters, x, z, h, slopePct, slopePct, slopePct, northFacing, distFromChannel, in dry, allowRoad: false);
    }

    /// <summary>
    /// Fast far-horizon open-water check using <see cref="MacroWatershed"/> lake depth and cirque tarns
    /// without triggering <see cref="LocalFluvialErosion"/> or <see cref="Hydrology"/> tiles.
    /// </summary>
    public bool IsFarMacroWater(Meter xMeters, Meter zMeters)
    {
        if (VoronoiTerrain is not null
            && VoronoiTerrain.TrySampleCirqueTarnSurfaceAslMeters(xMeters, zMeters, out _, out _))
            return true;
        int subX = WatershedHistoryConstants.WorldToSubCoord(xMeters);
        int subZ = WatershedHistoryConstants.WorldToSubCoord(zMeters);
        if (MacroWatershed.IsSubCellCarved(subX, subZ)
            && MacroWatershed.GetSubCellLakeDepthMeters(subX, subZ) > Meter.Create(0.05))
            return true;
        return !IsTrueScaleRockies && SampleMacroCarvedRawElevationMeters(xMeters, zMeters) <= WaterLevelMeters;
    }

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
    /// Single-pass effective bed elevation (including persisted dynamic bed edits) and authoritative
    /// static/watershed water sample (excluding transient live 2D <see cref="DynamicWater"/> waves/eddies)
    /// for deterministic cell terrain and static water-surface meshes.
    /// </summary>
    public void SampleElevationAndStaticWater(
        Meter xMeters,
        Meter zMeters,
        out Meter elevationMeters,
        out WaterSample staticWater)
    {
        SampleStaticCell(xMeters, zMeters, out Meter staticBedM, out staticWater);
        Fraction h = staticBedM.Meters();
        if (DynamicWater.HasBedEdits)
            h = (h + DynamicWater.SampleBedDeltaMeters(xMeters, zMeters).Meters()).LimitTo(MinElevationMeters, FMaxElev);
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

        if (water.IsSubmerged || water.WetnessFrac > F0_32)
        {
            if (IsWetBankGravelElev(h) || water.Kind is WaterKind.Creek or WaterKind.Rill or WaterKind.River)
                return "gravel";
            if (slopePct >= F9)
                return "gravel";
            if (!water.IsSubmerged && water.WetnessFrac < F0_82 && slopePct < F14)
                return "sand";
            return "mud";
        }

        Fraction distFromChannel = Fraction.Zero;
        if (!IsTrueScaleRockies)
        {
            (Fraction wx, Fraction wz) = DomainWarp(x, z);
            distFromChannel = SampleChannelDistance(wx, wz);
        }
        Fraction northFacing = slope > F0_02 ? coarseDhDz / slope : Fraction.Zero;
        return ClassifySurface(xMeters, zMeters, x, z, h, slopePct, fineSlopePct, oneMeterSlopePct, northFacing, distFromChannel, in water);
    }

    /// <summary>Hydrologic water sample (tarn, lake, rill, creek, river, depth, velocity, wetness) at (X, Z).</summary>
    public WaterSample WaterAt(Meter XMeters, Meter ZMeters)
    {
        if (DynamicWater.HasActiveBlocks && DynamicWater.TrySampleWater(XMeters, ZMeters, out WaterSample dynSample))
            return dynSample;
        return SampleStaticWater(XMeters, ZMeters);
    }

    /// <summary>Signed macro-valley Fastscape bed delta (metres, &lt;= 0) at (X, Z) for ContinentalDivideSpine, or 0 otherwise.</summary>
    public Meter SampleMacroCarveOffsetMeters(Meter xMeters, Meter zMeters)
        => TopographyProfile == TerrainTopographyProfile.ContinentalDivideSpine
            ? MacroWatershed.SampleCarvedBedDeltaMeters(xMeters, zMeters)
            : Meter.Zero;

    /// <summary>Static carved elevation before dynamic bed edits (used by <see cref="DynamicWaterField"/>).</summary>
    internal Meter SampleStaticElevationMeters(Meter XMeters, Meter ZMeters)
        => Meter.Meters(SampleStaticHeight(XMeters.Meters(), ZMeters.Meters()));

    /// <summary>Ensures macro watershed Fastscape carving is materialized around (X, Z).</summary>
    public void EnsureMacroWatershedAt(Meter xMeters, Meter zMeters)
        => MacroWatershed.DiscoverAtWorld(xMeters, zMeters);

    /// <summary>
    /// Attaches a shared <see cref="RockiesWeatherModel"/> to this terrain field so
    /// <see cref="WatershedHistory"/>, <see cref="Ecohydrology"/>, and <see cref="DynamicWater"/>
    /// all evaluate identical calendar forcing from one weather clock.
    /// </summary>
    public void AttachWeather(RockiesWeatherModel weather)
    {
        if (weather is null)
            throw new ArgumentNullException(nameof(weather));

        lock (_couplingLock)
        {
            bool changed = !ReferenceEquals(_attachedWeather, weather)
                || _watershedWeatherResetRevision != weather.ResetRevision;
            _attachedWeather = weather;
            if (changed)
            {
                if (_watershedHistory is not null)
                    _watershedHistory.ReanchorWeather(weather);
                if (_ecohydrology is not null)
                {
                    (WorldTimeSeconds wyStart, EcoMetTickSampler metSampler) = CreateEcoWeatherAnchor(weather);
                    _ecohydrology.ReanchorWeather(wyStart, metSampler);
                }
                _watershedWeatherResetRevision = weather.ResetRevision;
                _macroHydroReadCache.Clear();
                lock (_dailyHydroHistoryLock)
                    _dailyPartitionHydroHistory.Clear();
            }
        }
    }

    /// <summary>True when the 64 m ecohydrology cell (<paramref name="subX"/>, <paramref name="subZ"/>) has been spun up.</summary>
    public bool HasEcohydrologyCell(int subX, int subZ)
        => _ecohydrology is not null && _ecohydrology.HasCell(subX, subZ);

    /// <summary>Returns the clean read-only 64 m cell feature and ecohydrology coupling view.</summary>
    public EcoCellFeaturesView GetCellFeatures(int subX, int subZ, bool materializeIfCompacted = true)
        => Ecohydrology.GetCellFeatures(subX, subZ, materializeIfCompacted);

    /// <summary>
    /// Fast O(1) far-ring canopy summary for distant unvisited 64 m cells (0.5–3.8 km billboard rings).
    /// Returns the exact live/compacted cell summary when the cell already exists in <see cref="Ecohydrology"/>;
    /// otherwise evaluates equilibrium Peet (1981) guild LAI and seasonal phenology/curing from a single
    /// center-point site stencil without triggering 300-yr spin-up, hydrology macro-tile builds, or persistent allocations.
    /// </summary>
    public EcoCompactedCellSummary SampleFarCanopySummary(int subX, int subZ)
    {
        EcohydrologyField? eco = _ecohydrology;
        if (eco is not null && eco.TryGetCellSummary(subX, subZ, out EcoCompactedCellSummary liveSummary))
            return liveSummary;

        EquilibriumCanopyProfile prof = GetOrComputeEquilibriumCanopyProfile(subX, subZ);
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
        => _equilibriumCanopyCache.GetOrAdd((subX, subZ), key => ComputeEquilibriumCanopyProfile(key.SubX, key.SubZ));

    private EquilibriumCanopyProfile ComputeEquilibriumCanopyProfile(int subX, int subZ)
    {
        Meter wxM = WatershedHistoryConstants.SubToWorldCenterMeters(subX);
        Meter wzM = WatershedHistoryConstants.SubToWorldCenterMeters(subZ);
        Fraction x = wxM.Meters();
        Fraction z = wzM.Meters();

        Fraction hC = SampleRawHeight(x, z);
        Meter rawElev = Meter.Meters(hC);
        Meter localElev = Meter.Max(Meter.Meters(MinElevationMeters), rawElev);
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

        RockiesGeologySample geo = Geology.SampleAtPrecomputedSurface(wxM, wzM, rawElev, slope, laplacian, northness);
        Meter regolithM = geo.RegolithSoilThicknessMeters;
        Fraction rockFade = (IsTrueScaleRockies
                ? ModelMath.SmoothStep(Fraction.Of(0.58), Fraction.Of(0.85), slope)
                : ModelMath.SmoothStep(Fraction.Of(0.45), Fraction.Of(0.75), slope))
            .Max(IsTrueScaleRockies
                ? ModelMath.SmoothStep(TrueRockiesRegolithFadeStartAslMeters, TrueRockiesRegolithFadeEndAslMeters, aslM)
                : ModelMath.SmoothStep(BedrockMinElevMeters, BedrockMinElevMeters + F36, localElev.Meters()));
        if (rockFade > Fraction.Zero)
            regolithM = Meter.Meters(ModelMath.Lerp(regolithM.Meters(), Fraction.Of(0.06), rockFade));

        Fraction valleyMoist = ComputeRawValleyMoistureFrac(x, z);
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

        bool isAlpineRockOrSnow = (IsTrueScaleRockies
            ? aslM >= TrueRockiesBedrockMinAslMeters
            : localElev.Meters() >= BedrockMinElevMeters) || slope >= Fraction.Of(0.72);
        var site = new EcoSiteCondition(
            elevationMeters: aslM,
            slopeRad: slopeRad,
            aspectNorthCos: aspectNorthCos,
            horizonShadeFrac: horizonShade,
            regolithDepthMeters: regolithM,
            equilSoilSaturationFrac: equilSat,
            meanWindSpeedMps: meanWind,
            gustWindSpeedMps: gustWind,
            prevailingWindYawRad: AngleRad.Radians(Fraction.Of(0.35)),
            isFluvialChannel: isAlpineRockOrSnow,
            worldXMeters: wxM,
            worldZMeters: wzM);

        EcoAnnualClimateSummary cl = EcoClimatePhysics.ComputeAnnualSummary(in site);
        Fraction kf = cl.KrummholzHeightFactor;
        Fraction g0Base = Fraction.Zero, g1Base = Fraction.Zero, g2BaseFull = Fraction.Zero;
        Fraction suit3 = Fraction.Zero, suit4 = Fraction.Zero, suit5 = Fraction.Zero;

        if (!isAlpineRockOrSnow)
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
            g0Base, g1Base, g2BaseFull, suit3, suit4, suit5, !isAlpineRockOrSnow);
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

    private static SubCellVegetationCoupling EvaluateCouplingFromProfile(
        in EquilibriumCanopyProfile prof,
        Fraction doy,
        Fraction soilSaturationFrac)
    {
        EvaluateSeasonalGuildLais(
            in prof, doy,
            out Fraction g0, out Fraction g1, out Fraction g2,
            out Fraction g3, out Fraction g4, out Fraction g5,
            out Fraction decidPhen, out _);

        Fraction overstory = g0 + g1 + g2;
        Fraction understory = g3 + g4 + g5;
        Fraction sSat = soilSaturationFrac.Limit01();
        Fraction satAboveFc = ((sSat - EcohydrologySubCellState.SFc) / (Fraction.One - EcohydrologySubCellState.SFc)).Limit01();
        Meter zWt = prof.RegolithDepthMeters * (Fraction.One - satAboveFc);

        Span<Fraction> laiByGuild = stackalloc Fraction[6];
        laiByGuild[0] = g0;
        laiByGuild[1] = g1;
        laiByGuild[2] = g2;
        laiByGuild[3] = g3;
        laiByGuild[4] = g4;
        laiByGuild[5] = g5;

        ConductanceMps canopyCond = ConductanceMps.Zero;
        Fraction tinyLai = Fraction.Of(1e-4);
        for (int g = 0; g < 6; g++)
        {
            Fraction laiAct = laiByGuild[g];
            if (laiAct <= tinyLai)
                continue;
            ref readonly EcoGuildSpec sp = ref EcoGuildCatalog.Specs[g];
            Fraction fTheta = EcoGuildCatalog.FeddesMoisture(in sp, sSat, prof.RegolithDepthMeters, zWt);
            if (fTheta <= Fraction.Zero)
                continue;
            Fraction phen = g == (int)PlantGuild.MeadowGrass
                ? Fraction.One
                : (sp.IsEvergreen ? Fraction.One : decidPhen);
            canopyCond = canopyCond + sp.GsMaxMps * (laiAct * fTheta * phen);
        }

        return SubCellVegetationCoupling.FromLai(
            LeafAreaIndex.Of(overstory),
            LeafAreaIndex.Of(understory),
            activeTranspirationLai: LeafAreaIndex.Of(overstory + understory),
            canopyConductanceMps: canopyCond);
    }

    private Fraction ComputeFractionalDayOfYearForAttachedWeather()
    {
        RockiesWeatherModel? weather = _attachedWeather;
        if (weather is null)
            return Fraction.Of(121.0);

        Fraction totalDays = WatershedWeatherSamplers.ComputeImmutableStartTotalDays(weather)
            + weather.SimTimeSeconds.Seconds() / WatershedHistoryConstants.SecondsPerDayFrac;
        long dayFloor = totalDays.FloorToLong();
        return Fraction.Of(((dayFloor % 365L) + 365L) % 365L + 1L);
    }

    /// <summary>Persists a player tree felling stamp on 64 m sub-cell (<paramref name="subX"/>, <paramref name="subZ"/>).</summary>
    public bool ApplyPlayerTreeFelling(int subX, int subZ, PlayerFellingStamp stamp)
    {
        bool applied = Ecohydrology.ApplyPlayerFelling(subX, subZ, stamp);
        if (applied)
            _playerFelledSubCells[(subX, subZ)] = 1;
        return applied;
    }

    /// <summary>Persists a player tree felling stamp at world coordinates (<paramref name="xMeters"/>, <paramref name="zMeters"/>).</summary>
    public bool ApplyPlayerTreeFelling(
        Meter xMeters,
        Meter zMeters,
        ulong treeStableId,
        WorldTimeSeconds worldTime,
        AngleRad fallYawRad)
    {
        int subX = WatershedHistoryConstants.WorldToSubCoord(xMeters);
        int subZ = WatershedHistoryConstants.WorldToSubCoord(zMeters);
        bool applied = Ecohydrology.ApplyPlayerFelling(subX, subZ, new PlayerFellingStamp(worldTime, treeStableId, fallYawRad));
        if (applied)
            _playerFelledSubCells[(subX, subZ)] = 1;
        return applied;
    }

    /// <summary>Persists a player stick pickup stamp on 64 m sub-cell (<paramref name="subX"/>, <paramref name="subZ"/>).</summary>
    public bool ApplyPlayerStickPickup(int subX, int subZ, PlayerStickPickupStamp stamp)
        => Ecohydrology.ApplyPlayerStickPickup(subX, subZ, stamp);

    /// <summary>Persists a player stick pickup stamp at world coordinates (<paramref name="xMeters"/>, <paramref name="zMeters"/>).</summary>
    public bool ApplyPlayerStickPickup(
        Meter xMeters,
        Meter zMeters,
        ulong stickStableId,
        WorldTimeSeconds worldTime)
    {
        int subX = WatershedHistoryConstants.WorldToSubCoord(xMeters);
        int subZ = WatershedHistoryConstants.WorldToSubCoord(zMeters);
        return Ecohydrology.ApplyPlayerStickPickup(subX, subZ, new PlayerStickPickupStamp(worldTime, stickStableId));
    }

    /// <summary>
    /// Deterministically polls canonical 10-second live thunderstorm cloud-to-ground lightning slots in
    /// <c>(windowStart, windowEnd]</c> across loaded cells within <paramref name="cellRadius"/> of
    /// 64 m sub-cell <c>(centerSubX, centerSubZ)</c>.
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
        int centerSubX = WatershedHistoryConstants.WorldToSubCoord(centerXMeters);
        int centerSubZ = WatershedHistoryConstants.WorldToSubCoord(centerZMeters);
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
            int centerSubX = WatershedHistoryConstants.WorldToSubCoord(centerXMeters);
            int centerSubZ = WatershedHistoryConstants.WorldToSubCoord(centerZMeters);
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
    /// reading live 2 m <see cref="Unified2mHydrology"/> when attached and covered, then caught-up
    /// <see cref="WatershedHistory"/> state when initialized, and falling back cleanly to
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

        int subX = WatershedHistoryConstants.WorldToSubCoord(xMeters);
        int subZ = WatershedHistoryConstants.WorldToSubCoord(zMeters);

        WatershedHydrologyHistory? history = _watershedHistory;
        if (history is not null)
        {
            var subCoord = new SubCellCoord(subX, subZ);
            if (TryGetMacroReadSnapshot(history, subCoord.MacroCell, out MacroCellHydrologyReadSnapshot? snap)
                && snap is not null)
            {
                int localIdx = subCoord.LocalSubIndex;
                if (snap.IsInitialized[localIdx])
                    return snap.SoilSaturationFrac[localIdx];
            }
        }

        EcohydrologyField? eco = _ecohydrology;
        if (eco is not null && eco.TryGetCell(subX, subZ, out EcohydrologySubCellState? ecoCell) && ecoCell is not null)
            return ecoCell.SoilSaturationFrac;

        return SampleEcoSiteCondition(xMeters, zMeters).EquilSoilSaturationFrac;
    }

    /// <summary>
    /// Re-entrancy-safe authoritative soil saturation fraction [0, 1] at (<paramref name="xMeters"/>, <paramref name="zMeters"/>)
    /// intended for direct binding into <see cref="EcohydrologyField"/> per-tree/per-log/per-stick moisture queries:
    /// prefers 2 m <see cref="Unified2mHydrology"/>, then <see cref="WatershedHistory"/>, then equilibrium site moisture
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

        WatershedHydrologyHistory? history = _watershedHistory;
        if (history is not null)
        {
            int subX = WatershedHistoryConstants.WorldToSubCoord(xMeters);
            int subZ = WatershedHistoryConstants.WorldToSubCoord(zMeters);
            var subCoord = new SubCellCoord(subX, subZ);
            if (TryGetMacroReadSnapshot(history, subCoord.MacroCell, out MacroCellHydrologyReadSnapshot? snap)
                && snap is not null)
            {
                int localIdx = subCoord.LocalSubIndex;
                if (snap.IsInitialized[localIdx])
                    return snap.SoilSaturationFrac[localIdx];
            }
        }

        return SampleEcoSiteCondition(xMeters, zMeters).EquilSoilSaturationFrac;
    }

    /// <summary>
    /// Samples caught-up snow water equivalent (m) at (<paramref name="xMeters"/>, <paramref name="zMeters"/>),
    /// preferring 2 m <see cref="Unified2mHydrology"/> when attached and covered, then <see cref="WatershedHistory"/>.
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

        WatershedHydrologyHistory? history = _watershedHistory;
        if (history is null)
        {
            snowSweMeters = Meter.Zero;
            return false;
        }

        int subX = WatershedHistoryConstants.WorldToSubCoord(xMeters);
        int subZ = WatershedHistoryConstants.WorldToSubCoord(zMeters);
        var subCoord = new SubCellCoord(subX, subZ);
        if (TryGetMacroReadSnapshot(history, subCoord.MacroCell, out MacroCellHydrologyReadSnapshot? snap)
            && snap is not null)
        {
            int localIdx = subCoord.LocalSubIndex;
            if (snap.IsInitialized[localIdx])
            {
                snowSweMeters = snap.SnowSweMeters[localIdx];
                return true;
            }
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
    /// Returns the live watershed reach discharge ratio <c>Q(reach, t) / Q_ref</c> clamped to [0.20, 2.50]
    /// from <see cref="WatershedHistory"/> at (<paramref name="xMeters"/>, <paramref name="zMeters"/>),
    /// replacing the legacy instant <c>SampleRunoffMultiplierFrac</c> shortcut.
    /// </summary>
    public Fraction SampleWatershedFlowScaleFrac(Meter xMeters, Meter zMeters)
    {
        WatershedHydrologyHistory? history = _watershedHistory;
        if (history is null)
            return Fraction.One;

        // Discharge-weighted bilinear interpolation across the 4 surrounding 64 m sub-cell centers
        // ensures C^0 flow-scale continuity across 64 m seams and prevents a river bank straddling a
        // sub-cell border from inheriting an adjacent dry hillslope's baseflow instead of the river's.
        Fraction subSpan = WatershedHistoryConstants.SubCellSizeMeters.Meters();
        Fraction fx = xMeters.Meters() / subSpan - F0_5;
        Fraction fz = zMeters.Meters() / subSpan - F0_5;
        int sx0 = fx.FloorToInt();
        int sz0 = fz.FloorToInt();
        Fraction tx = fx - Fraction.Of(sx0);
        Fraction tz = fz - Fraction.Of(sz0);

        Fraction qFloor = Fraction.Of(0.005);
        Fraction sumScale = Fraction.Zero;
        Fraction sumW = Fraction.Zero;
        for (int dz = 0; dz <= 1; dz++)
        {
            Fraction wz = dz == 0 ? (Fraction.One - tz) : tz;
            if (wz <= Fraction.Zero)
                continue;
            int sz = sz0 + dz;
            for (int dx = 0; dx <= 1; dx++)
            {
                Fraction wx = dx == 0 ? (Fraction.One - tx) : tx;
                if (wx <= Fraction.Zero)
                    continue;
                int sx = sx0 + dx;
                var sc = new SubCellCoord(sx, sz);
                if (TryGetMacroReadSnapshot(history, sc.MacroCell, out MacroCellHydrologyReadSnapshot? snap)
                    && snap is not null
                    && snap.IsInitialized[sc.LocalSubIndex])
                {
                    Fraction w = wx * wz * (snap.MacroDischargeM3PerSec[sc.LocalSubIndex] + qFloor);
                    sumScale = sumScale + snap.FlowScaleFrac[sc.LocalSubIndex] * w;
                    sumW = sumW + w;
                }
            }
        }

        if (sumW > Fraction.Zero)
            return sumScale / sumW;

        return Fraction.One;
    }

    /// <summary>Returns the live pond stage elevation (m) at (<paramref name="xMeters"/>, <paramref name="zMeters"/>), or 0 if no pond exists in the owning partition.</summary>
    public Meter SampleWatershedPondStageMeters(Meter xMeters, Meter zMeters)
    {
        WatershedHydrologyHistory? history = _watershedHistory;
        if (history is null)
            return Meter.Zero;

        int subX = WatershedHistoryConstants.WorldToSubCoord(xMeters);
        int subZ = WatershedHistoryConstants.WorldToSubCoord(zMeters);
        var subCoord = new SubCellCoord(subX, subZ);

        if (TryGetMacroReadSnapshot(history, subCoord.MacroCell, out MacroCellHydrologyReadSnapshot? snap)
            && snap is not null)
            return snap.PondStageMeters[subCoord.LocalSubIndex];

        return Meter.Zero;
    }

    /// <summary>
    /// Samples the live caught-up pond or player-impoundment stage elevation strictly owned by the 64 m sub-cell
    /// containing (<paramref name="xMeters"/>, <paramref name="zMeters"/>).
    /// </summary>
    internal bool TrySampleLocalWatershedPondStageMeters(
        Meter xMeters,
        Meter zMeters,
        out Meter stageMeters,
        out bool isPlayerImpoundment)
    {
        WatershedHydrologyHistory? history = _watershedHistory;
        if (history is null)
        {
            stageMeters = Meter.Zero;
            isPlayerImpoundment = false;
            return false;
        }

        int subX = WatershedHistoryConstants.WorldToSubCoord(xMeters);
        int subZ = WatershedHistoryConstants.WorldToSubCoord(zMeters);
        var subCoord = new SubCellCoord(subX, subZ);

        if (TryGetMacroReadSnapshot(history, subCoord.MacroCell, out MacroCellHydrologyReadSnapshot? snap)
            && snap is not null)
        {
            int localIdx = subCoord.LocalSubIndex;
            if (snap.IsInitialized[localIdx] && snap.HasLocalPond[localIdx])
            {
                stageMeters = snap.LocalPondStageMeters[localIdx];
                isPlayerImpoundment = snap.IsLocalPlayerImpoundment[localIdx];
                return true;
            }
        }

        stageMeters = Meter.Zero;
        isPlayerImpoundment = false;
        return false;
    }

    /// <summary>
    /// Discovers upstream <see cref="MacroWatershedGrid"/> sub-cells feeding (<paramref name="xMeters"/>, <paramref name="zMeters"/>),
    /// registers and links them in <see cref="WatershedHistory"/>, and advances the traced upstream watershed batch
    /// and coupled <see cref="Ecohydrology"/> in lockstep per canonical tick to <paramref name="targetWorldTime"/>
    /// over one unified vertical water column (zero double-ET, zero split-brain soil moisture).
    /// </summary>
    public void AdvanceWatershedAndEcohydrologyTo(
        Meter xMeters,
        Meter zMeters,
        WorldTimeSeconds targetWorldTime,
        bool materializeTargetEcoCell = true)
    {
        int targetSubX = WatershedHistoryConstants.WorldToSubCoord(xMeters);
        int targetSubZ = WatershedHistoryConstants.WorldToSubCoord(zMeters);

        // 1. Discover upstream macro-cells for every positive-weight bilinear 64 m sub-cell corner
        //    so discharge-weighted bilinear FlowScaleFrac sampling is strictly observer-independent.
        Fraction subSpan = WatershedHistoryConstants.SubCellSizeMeters.Meters();
        Fraction fx = xMeters.Meters() / subSpan - F0_5;
        Fraction fz = zMeters.Meters() / subSpan - F0_5;
        int sx0 = fx.FloorToInt();
        int sz0 = fz.FloorToInt();
        Fraction tx = fx - Fraction.Of(sx0);
        Fraction tz = fz - Fraction.Of(sz0);
        Span<int> cornerSubX = stackalloc int[4];
        Span<int> cornerSubZ = stackalloc int[4];
        int cornerCount = 0;
        for (int dz = 0; dz <= 1; dz++)
        {
            if ((dz == 0 ? (Fraction.One - tz) : tz) <= Fraction.Zero)
                continue;
            int sz = sz0 + dz;
            for (int dx = 0; dx <= 1; dx++)
            {
                if ((dx == 0 ? (Fraction.One - tx) : tx) <= Fraction.Zero)
                    continue;
                int sx = sx0 + dx;
                cornerSubX[cornerCount] = sx;
                cornerSubZ[cornerCount] = sz;
                cornerCount++;
            }
        }

        for (int c = 0; c < cornerCount; c++)
        {
            MacroWatershed.DiscoverCell(
                MacroWatershedGrid.SubToMacroCoord(cornerSubX[c]),
                MacroWatershedGrid.SubToMacroCoord(cornerSubZ[c]));
        }

        if (materializeTargetEcoCell)
            Ecohydrology.GetOrSpinUpCell(targetSubX, targetSubZ);

        WatershedHydrologyHistory history = WatershedHistory;
        RockiesWeatherModel weather = Weather;

        lock (_couplingLock)
        {
            if (weather.ResetRevision != _watershedWeatherResetRevision)
            {
                history.ReanchorWeather(weather);
                if (_ecohydrology is not null)
                {
                    (WorldTimeSeconds wyStart, EcoMetTickSampler metSampler) = CreateEcoWeatherAnchor(weather);
                    _ecohydrology.ReanchorWeather(wyStart, metSampler);
                }
                _watershedWeatherResetRevision = weather.ResetRevision;
                _macroHydroReadCache.Clear();
                lock (_dailyHydroHistoryLock)
                    _dailyPartitionHydroHistory.Clear();
            }

            for (int c = 0; c < cornerCount; c++)
            {
                int csx = cornerSubX[c];
                int csz = cornerSubZ[c];
                EnsureConnectedMacroCellsRegisteredLocked(
                    history,
                    MacroWatershedGrid.SubToMacroCoord(csx),
                    MacroWatershedGrid.SubToMacroCoord(csz));
                history.AdvanceUpstreamWatershedTo(csx, csz, targetWorldTime);
            }
            RefreshMacroReadSnapshotsLocked(history);

            if (materializeTargetEcoCell
                && _ecohydrology is not null
                && _ecohydrology.TryGetCell(targetSubX, targetSubZ, out EcohydrologySubCellState? ecoCell)
                && ecoCell is not null)
            {
                var targetSubCoord = new SubCellCoord(targetSubX, targetSubZ);
                if (history.TryGetCell(targetSubCoord.MacroCell, out MacroCellHydrologyState? targetCell) && targetCell is not null)
                {
                    int localIdx = targetSubCoord.LocalSubIndex;
                    int partId = targetCell.SubToPartitionId[localIdx];
                    if (targetCell.IsPartitionInitialized(partId))
                    {
                        WorldTimeSeconds partTime = targetCell.GetPartitionLastUpdatedTime(partId);
                        CatchUpLateMaterializedEcoCellLocked(history, targetCell, partId, localIdx, targetSubX, targetSubZ, ecoCell, partTime);
                    }
                }
            }
        }
    }

    /// <summary>
    /// Records and immediately propagates a player log/boulder dam or trench modification into
    /// <see cref="WatershedHistory"/>'s <see cref="BasinStageStorageState"/> so water backs up or
    /// drains genuinely off-screen while the player is kilometers away.
    /// </summary>
    internal void ApplyPlayerHydraulicModification(
        Meter xMeters,
        Meter zMeters,
        Meter sillDeltaMeters,
        AreaM2 damGapAreaM2)
    {
        int subX = WatershedHistoryConstants.WorldToSubCoord(xMeters);
        int subZ = WatershedHistoryConstants.WorldToSubCoord(zMeters);
        var key = (subX, subZ);

        lock (_couplingLock)
        {
            bool hasExisting = _playerHydraulicStamps.TryGetValue(key, out var existing);
            bool hasWatershedPond = false;
            if (_watershedHistory is not null)
            {
                var subCoord = new SubCellCoord(subX, subZ);
                if (_watershedHistory.TryGetCell(subCoord.MacroCell, out MacroCellHydrologyState? cell) && cell is not null)
                    hasWatershedPond = cell.HasPondInSubCellPartition(subCoord.LocalSubIndex);
            }

            // Do not accumulate phantom negative sill or gap stamps on free-flowing reaches with no dam or pond.
            if (sillDeltaMeters <= Meter.Zero && !hasExisting && !hasWatershedPond)
                return;

            Meter nextSill = (hasExisting ? existing.SillDeltaMeters : Meter.Zero) + sillDeltaMeters;
            AreaM2 nextGap = AreaM2.Max(AreaM2.Zero, (hasExisting ? existing.DamGapAreaM2 : AreaM2.Zero) + damGapAreaM2);
            if (nextSill <= Meter.Zero)
            {
                if (!hasWatershedPond)
                {
                    _playerHydraulicStamps.Remove(key);
                }
                else
                {
                    nextGap = AreaM2.Zero;
                    if (nextSill == Meter.Zero)
                        _playerHydraulicStamps.Remove(key);
                    else
                        _playerHydraulicStamps[key] = (nextSill, nextGap);
                }
            }
            else
            {
                _playerHydraulicStamps[key] = (nextSill, nextGap);
            }

            if (_watershedHistory is not null)
            {
                _watershedHistory.ApplyPlayerHydraulicEdit(subX, subZ, sillDeltaMeters, damGapAreaM2);
                RefreshMacroReadSnapshotsLocked(_watershedHistory);
            }
        }
    }

    /// <summary>
    /// Samples the static physical site condition (ASL elevation, slope, northness aspect,
    /// regolith depth, equilibrium soil saturation, wind exposure, and fluvial channel mask)
    /// for <see cref="EcohydrologyField"/> without invoking fine 2 m erosion tiles on dry slopes.
    /// </summary>
    public EcoSiteCondition SampleEcoSiteCondition(Meter xMeters, Meter zMeters)
    {
        Fraction x = xMeters.Meters();
        Fraction z = zMeters.Meters();
        Fraction hC = SampleRawHeight(x, z);
        Meter rawElev = Meter.Meters(hC);
        Meter localElev = Meter.Max(Meter.Meters(MinElevationMeters), rawElev);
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
        Fraction rockFade = (IsTrueScaleRockies
                ? ModelMath.SmoothStep(Fraction.Of(0.58), Fraction.Of(0.85), slope)
                : ModelMath.SmoothStep(Fraction.Of(0.45), Fraction.Of(0.75), slope))
            .Max(IsTrueScaleRockies
                ? ModelMath.SmoothStep(TrueRockiesRegolithFadeStartAslMeters, TrueRockiesRegolithFadeEndAslMeters, aslM)
                : ModelMath.SmoothStep(BedrockMinElevMeters, BedrockMinElevMeters + F36, localElev.Meters()));
        if (rockFade > Fraction.Zero)
            regolithM = Meter.Meters(ModelMath.Lerp(regolithM.Meters(), Fraction.Of(0.06), rockFade));

        // Pure raw-terrain D8 stream graph avoids MacroWatershed carving-order drift during 300-yr site sampling.
        HydrologyField rawHydro = Volatile.Read(ref _rawEcoStreamHydrology) ?? InitRawEcoStreamHydrology();
        NearestStreamSample nearest = rawHydro.FindNearestStream(xMeters, zMeters, Meter.Create(24.0));
        bool hasLake = rawHydro.TrySampleStandingLakeAt(
            xMeters, zMeters, localElev, Meter.Zero, Meter.Zero,
            out _, out Fraction lakeShoreWetness);

        bool isFluvial = hasLake
            || (nearest.Found && nearest.DistanceMeters <= Meter.Max(
                Meter.Create(1.5),
                nearest.ChannelWidthMeters * F0_5 * FFluvialClearanceWidthMult));

        Fraction riparianBoost = nearest.Found
            ? (Fraction.One - ModelMath.SmoothStep(Meter.Create(2.0), Meter.Create(22.0), nearest.DistanceMeters)) * Fraction.Of(0.32)
            : Fraction.Zero;
        if (hasLake)
            riparianBoost = Fraction.Max(riparianBoost, lakeShoreWetness * Fraction.Of(0.35));

        Fraction aspectMoist = Fraction.Of(0.11) * aspectNorthCos;
        Fraction slopeDrain = Fraction.Of(0.18) * ModelMath.SmoothStep(Fraction.Of(0.12), Fraction.Of(0.55), slope);
        Fraction moistureNoise = (Fbm2(x * F0_016, z * F0_016, _seedMoisture) - F0_5) * Fraction.Of(0.14);
        Fraction equilSat = (Fraction.Of(0.46) + aspectMoist + riparianBoost + moistureNoise - slopeDrain)
            .LimitTo(Fraction.Of(0.20), Fraction.Of(0.92));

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
            prevailingWindYawRad: AngleRad.Radians(Fraction.Of(0.35)),
            isFluvialChannel: isFluvial,
            worldXMeters: xMeters,
            worldZMeters: zMeters);
    }

    private HydrologyField InitRawEcoStreamHydrology()
    {
        var created = new HydrologyField(RawElevationAt, Seed);
        return Interlocked.CompareExchange(ref _rawEcoStreamHydrology, created, null) ?? created;
    }

    private Fraction ComputeRawValleyMoistureFrac(Fraction xMeters, Fraction zMeters)
    {
        if (VoronoiTerrain is { } voronoi)
        {
            AreaM2 drainArea = voronoi.SampleDrainageAreaM2(Meter.Meters(xMeters), Meter.Meters(zMeters));
            return ModelMath.SmoothStep(Fraction.Of(80_000.0), Fraction.Of(2_500_000.0), drainArea.SquareMeters())
                * Fraction.Of(0.24);
        }

        // Pure raw valley-proximity moisture proxy (zero HydrologyField/MacroWatershed mutation or carve-order drift).
        (Fraction warpedX, Fraction warpedZ) = DomainWarp(xMeters, zMeters);
        Fraction channelDist = SampleChannelDistance(warpedX, warpedZ);
        return (Fraction.One - ModelMath.SmoothStep(Fraction.Of(0.008), Fraction.Of(0.065), channelDist)) * Fraction.Of(0.24);
    }

    private Meter SampleMacroCarvedRawElevationMeters(Meter xMeters, Meter zMeters)
        => Meter.Max(Meter.Meters(MinElevationMeters), RawElevationAt(xMeters, zMeters) + SampleMacroCarveOffsetMeters(xMeters, zMeters));

    private bool IsEcoStemSiteClear(Meter xMeters, Meter zMeters, Meter clearanceRadiusMeters)
    {
        Fraction x = xMeters.Meters();
        Fraction z = zMeters.Meters();
        Meter rawElev = RawElevationAt(xMeters, zMeters);
        Meter macroDelta = SampleMacroCarveOffsetMeters(xMeters, zMeters);
        Meter localElev = Meter.Max(Meter.Meters(MinElevationMeters), rawElev + macroDelta);
        Fraction h = localElev.Meters();

        // 1. Pure static raw-surface gradients (zero DynamicWater bed edits, zero 2 m SPACE tile builds).
        (Fraction dhdx, Fraction dhdz) = SampleRawGradient(x, z, GradientCoarseStepMeters);
        Fraction slope = (dhdx * dhdx + dhdz * dhdz).Sqrt();
        Fraction slopePct = slope * F100;

        EvaluateAlpineRockThresholds(
            h,
            out Fraction rockSlopeThresholdPct,
            out Fraction rockLocalThresholdPct,
            out _,
            out bool atBedrockElev,
            out bool atHighRockStepElev,
            out _,
            out _);
        if (atBedrockElev || slopePct >= rockSlopeThresholdPct)
            return false;

        Fraction trailWave = (Fbm2(x * F0_0035 + F2_4, z * F0_0035 - F6_1, _seedTrail) - F0_5).Abs();
        bool onTrailBand = trailWave < F0_0024
            && IsElevationInTrailBand(h)
            && slopePct < TrailMaxSlopePct;

        Fraction northFacing = slope > F0_02 ? dhdz / slope : Fraction.Zero;
        bool isSnowCandidate = IsSnowLineSurface(x, z, h, northFacing, slopePct, Fraction.Zero);
        Fraction secondaryRockSlopePct = IsTrueScaleRockies ? F52 : F36;
        bool needFineGrad = onTrailBand || isSnowCandidate || atHighRockStepElev || slopePct >= secondaryRockSlopePct;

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

            if (IsSnowLineSurface(x, z, h, northFacing, slopePct, localSlopePct))
                return false;

            if ((atHighRockStepElev && localSlopePct >= F25)
                || (slopePct >= secondaryRockSlopePct && localSlopePct >= rockLocalThresholdPct))
                return false;
        }

        // 2. Standing lakes & 24 m stream clearance (zero 2 m SPACE invocation during ecohydrology spin-up).
        bool hasLake = Hydrology.TrySampleStandingLakeAt(
            xMeters, zMeters, localElev, macroDelta, Meter.Zero,
            out _, out Fraction lakeShoreWetness);
        if (hasLake || lakeShoreWetness > FFluvialClearanceMaxWetnessFrac)
            return false;

        // Enforce at least 2.0 m static fluvial channel clearance during spin-up/recruitment so tight
        // creek bends stay clear of trunks without filtering live trees during snowmelt floods or dam backups.
        Fraction clearanceFrac = Fraction.Max(Fraction.Of(2.0), clearanceRadiusMeters.Meters()).LimitTo(Fraction.Zero, FMaxElev);
        NearestStreamSample nearest = Hydrology.FindNearestStream(xMeters, zMeters, Meter.Meters(F16 + clearanceFrac));
        if (nearest.Found)
        {
            Fraction halfW = (nearest.ChannelWidthMeters.Meters() * F0_5)
                .Max(HydrologyField.MinResolvableBedHalfWidthFraction);
            Fraction minClearance = (halfW * FFluvialClearanceWidthMult).Max(halfW + Fraction.Of(2.5)) + clearanceFrac;
            if (nearest.DistanceMeters.Meters() < minClearance)
                return false;
        }

        // Check canonical baseline (1.0x flow) water/carve/wetness & creek flood-terrace clearance unconditionally
        // so wide floodplains (> 10.5 m or beyond FindNearestStream) never admit trees that IsClearOfFluvialChannel rejects.
        WaterSample hs = SampleBaselineStaticWater(xMeters, zMeters);
        if (hs.IsSubmerged
            || hs.BedCarveMeters > FFluvialClearanceMaxCarveMeters
            || hs.WetnessFrac > FFluvialClearanceMaxWetnessFrac)
            return false;

        if (nearest.Found
            && nearest.DischargeM3PerSec >= DischargeM3PerSec.M3PerSec(Fraction.Of(0.10))
            && nearest.DistanceMeters <= Meter.Create(9.6)
            && localElev <= hs.WaterSurfaceMeters + Meter.Create(0.95))
            return false;

        return true;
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
        long wyStartDay = WatershedHydrologyPhysics.ComputeWaterYearStartDay(
            WatershedWeatherSamplers.ComputeImmutableStartDayOfYear(weather));
        WorldTimeSeconds wyStart = WorldTimeSeconds.FromDays(Fraction.Of(wyStartDay));
        Fraction startTotalDays = WatershedWeatherSamplers.ComputeImmutableStartTotalDays(weather);
        Fraction sixHoursSec = Fraction.Of(6.0) * WatershedHistoryConstants.SecondsPerHourFrac;
        Fraction half = Fraction.Of(0.5);
        WatershedTickWeatherFrameBuilder baselineFrameBuilder = GetOrCreateBaselineAutoFrameBuilderLocked(weather);
        RockiesWeatherModel baselineAutoWeather = weather.CreateAutoBaselineClone();
        WatershedTickWeatherFrameBuilder frameBuilder = WatershedWeatherSamplers.CreateRockiesTickFrameBuilder(weather);

        EcoMetTickSampler sampler = (ulong _, WorldTimeSeconds worldTime, WorldSeconds durationSeconds, in EcoSiteCondition site, bool _) =>
        {
            Fraction totalDays = startTotalDays + worldTime.ToWorldDays();
            long dayFloor = totalDays.FloorToLong();
            int doy = (int)(((dayFloor % 365L) + 365L) % 365L) + 1;
            if (durationSeconds >= WatershedHistoryConstants.SecondsPerDay)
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
                Fraction.Of(worldTime.ToWorldDays().FloorToLong()) * WatershedHistoryConstants.SecondsPerDayFrac + sixHoursSec);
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

    private bool TrySampleAuthoritativeDailyHydrology(
        int subX,
        int subZ,
        long dayIdx,
        out Fraction soilSaturationFrac,
        out Meter groundSweMeters,
        out WorldSeconds daysSinceRain)
    {
        if (_watershedHistory is { } history)
        {
            var subCoord = new SubCellCoord(subX, subZ);
            if (history.TryGetCell(subCoord.MacroCell, out MacroCellHydrologyState? cell) && cell is not null)
            {
                int localIdx = subCoord.LocalSubIndex;
                int partitionId = cell.SubToPartitionId[localIdx];
                int posInPartition = Array.IndexOf(cell.GetPartitionSubCellIndices(partitionId), localIdx);
                if (TryGetDailyPartitionHydroSnapshot(
                    cell.Coord, partitionId, posInPartition, dayIdx,
                    out soilSaturationFrac, out groundSweMeters, out daysSinceRain))
                {
                    return true;
                }
            }
        }

        soilSaturationFrac = Fraction.Zero;
        groundSweMeters = Meter.Zero;
        daysSinceRain = WorldSeconds.Zero;
        return false;
    }

    private bool TryGetDailyPartitionHydroSnapshot(
        MacroCellCoord macroCoord,
        int partitionId,
        int posInPartition,
        long dayIdx,
        out Fraction soilSat,
        out Meter snowSwe,
        out WorldSeconds daysSinceRain)
    {
        if (posInPartition >= 0)
        {
            lock (_dailyHydroHistoryLock)
            {
                if (_dailyPartitionHydroHistory.TryGetValue((macroCoord, partitionId), out var dailyByDay)
                    && dailyByDay.TryGetValue(dayIdx, out PartitionDailyHydroSnapshot snap)
                    && posInPartition < snap.SoilSat.Length)
                {
                    soilSat = snap.SoilSat[posInPartition];
                    snowSwe = snap.SnowSwe[posInPartition];
                    daysSinceRain = snap.DaysSinceRain[posInPartition];
                    return true;
                }
            }
        }

        soilSat = Fraction.Zero;
        snowSwe = Meter.Zero;
        daysSinceRain = WorldSeconds.Zero;
        return false;
    }

    private void CatchUpLateMaterializedEcoCellLocked(
        WatershedHydrologyHistory history,
        MacroCellHydrologyState cell,
        int partitionId,
        int localIdx,
        int worldSubX,
        int worldSubZ,
        EcohydrologySubCellState ecoCell,
        WorldTimeSeconds partitionTime)
    {
        EcohydrologyField? eco = _ecohydrology;
        if (eco is null || ecoCell.LastUpdatedWorldTime >= partitionTime)
            return;

        long startDay = ecoCell.LastUpdatedWorldTime.ToWorldDays().FloorToLong();
        long endDay = partitionTime.ToWorldDays().FloorToLong();
        if (endDay <= startDay)
            return;

        Meter wx = WatershedHistoryConstants.SubToWorldCenterMeters(worldSubX);
        Meter wz = WatershedHistoryConstants.SubToWorldCenterMeters(worldSubZ);
        Fraction fallbackSoilSat = cell.SampleSoilSaturationFracByLocalIdx(localIdx);
        Meter fallbackSnowSwe = cell.SnowSweMeters[localIdx];
        WorldSeconds fallbackDaysSinceRain = cell.DaysSinceRain[localIdx];

        int[] subIndices = cell.GetPartitionSubCellIndices(partitionId);
        int posInPartition = Array.IndexOf(subIndices, localIdx);

        for (long d = startDay; d < endDay; d++)
        {
            if (!TryGetDailyPartitionHydroSnapshot(
                cell.Coord, partitionId, posInPartition, d,
                out Fraction soilSat, out Meter snowSwe, out WorldSeconds daysSinceRain))
            {
                soilSat = fallbackSoilSat;
                snowSwe = fallbackSnowSwe;
                daysSinceRain = fallbackDaysSinceRain;
            }

            WorldTimeSeconds dayStart = WorldTimeSeconds.FromDays(Fraction.Of(d));
            WorldTimeSeconds dayEnd = WorldTimeSeconds.FromDays(Fraction.Of(d + 1L));
            WatershedTickWeatherFrame dayFrame = dayStart < WorldTimeSeconds.Epoch
                ? GetOrCreateBaselineAutoFrameBuilderLocked(Weather)(dayStart, WatershedHistoryConstants.SecondsPerDay, true)
                : history.BuildDailyWeatherFrame(dayStart);
            WatershedWeatherForcing forcing = dayFrame.EvaluateAt(
                wx, wz, cell.ElevationAslMeters[localIdx],
                cell.NormalXFrac[localIdx], cell.NormalYFrac[localIdx], cell.NormalZFrac[localIdx]);
            int doy = ComputeDayOfYearForWorldTime(dayStart);
            eco.SyncMidnightFromWatershed(
                worldSubX,
                worldSubZ,
                dayEnd,
                soilSat,
                snowSwe,
                daysSinceRain,
                in forcing,
                doy);
        }
    }

    private SubCellVegetationCoupling SampleCoupledVegetationForWatershed(
        int worldSubX,
        int worldSubZ,
        WorldTimeSeconds tickStartTime,
        Fraction soilSaturationFrac)
    {
        // Strict visited/unvisited observer independence: unmodified cells (visited or unvisited) evaluate
        // the exact same O(1) deterministic Peet/Feddes/phenology coupling without 300-yr spin-ups inside _couplingLock;
        // only cells with explicit player tree felling read live mutated canopy coupling.
        if (_playerFelledSubCells.ContainsKey((worldSubX, worldSubZ))
            && _ecohydrology is not null
            && _ecohydrology.TryGetCell(worldSubX, worldSubZ, out EcohydrologySubCellState? felledCell)
            && felledCell is not null)
        {
            return EcohydrologyField.CreateVegetationCoupling(felledCell, soilSaturationFrac);
        }

        EquilibriumCanopyProfile prof = GetOrComputeEquilibriumCanopyProfile(worldSubX, worldSubZ);
        Fraction doy = Fraction.Of(ComputeDayOfYearForWorldTime(tickStartTime));
        return EvaluateCouplingFromProfile(in prof, doy, soilSaturationFrac);
    }

    private void OnWatershedPartitionMidnight(
        MacroCellHydrologyState cell,
        int partitionId,
        WorldTimeSeconds midnightWorldTime,
        WatershedTickWeatherFrame dayFrame)
    {
        int[] subIndices = cell.GetPartitionSubCellIndices(partitionId);
        var soilSatSnap = new Fraction[subIndices.Length];
        var snowSweSnap = new Meter[subIndices.Length];
        var daysSinceRainSnap = new WorldSeconds[subIndices.Length];
        for (int i = 0; i < subIndices.Length; i++)
        {
            int s = subIndices[i];
            soilSatSnap[i] = cell.SampleSoilSaturationFracByLocalIdx(s);
            snowSweSnap[i] = cell.SnowSweMeters[s];
            daysSinceRainSnap[i] = cell.DaysSinceRain[s];
        }

        WorldTimeSeconds dayStart = midnightWorldTime - WatershedHistoryConstants.SecondsPerDay;
        long dayIdx = dayStart.ToWorldDays().FloorToLong();
        lock (_dailyHydroHistoryLock)
        {
            var partKey = (cell.Coord, partitionId);
            if (!_dailyPartitionHydroHistory.TryGetValue(partKey, out var dailyByDay))
            {
                dailyByDay = new Dictionary<long, PartitionDailyHydroSnapshot>();
                _dailyPartitionHydroHistory[partKey] = dailyByDay;
            }
            dailyByDay[dayIdx] = new PartitionDailyHydroSnapshot(soilSatSnap, snowSweSnap, daysSinceRainSnap);
            if (dailyByDay.Count > MaxRetainedDailyHydroDays)
                dailyByDay.Remove(dayIdx - MaxRetainedDailyHydroDays);
        }

        EcohydrologyField? eco = _ecohydrology;
        if (eco is null)
            return;

        int dayOfYear = ComputeDayOfYearForWorldTime(dayStart);
        for (int i = 0; i < subIndices.Length; i++)
        {
            int s = subIndices[i];
            int wsx = cell.Sub0WorldX + (s % MacroCellHydrologyState.SubAxis);
            int wsz = cell.Sub0WorldZ + (s / MacroCellHydrologyState.SubAxis);
            if (!eco.HasCell(wsx, wsz))
                continue;

            Meter wx = WatershedHistoryConstants.SubToWorldCenterMeters(wsx);
            Meter wz = WatershedHistoryConstants.SubToWorldCenterMeters(wsz);
            WatershedWeatherForcing forcing = dayFrame.EvaluateAt(
                wx, wz, cell.ElevationAslMeters[s],
                cell.NormalXFrac[s], cell.NormalYFrac[s], cell.NormalZFrac[s]);

            eco.SyncMidnightFromWatershed(
                wsx,
                wsz,
                midnightWorldTime,
                soilSatSnap[i],
                snowSweSnap[i],
                daysSinceRainSnap[i],
                in forcing,
                dayOfYear);
        }
    }

    private void OnWatershedPartitionReset(MacroCellHydrologyState cell, int partitionId)
    {
        lock (_dailyHydroHistoryLock)
            _dailyPartitionHydroHistory.Remove((cell.Coord, partitionId));

        EcohydrologyField? eco = _ecohydrology;
        if (eco is null)
            return;

        int[] subIndices = cell.GetPartitionSubCellIndices(partitionId);
        for (int i = 0; i < subIndices.Length; i++)
        {
            int s = subIndices[i];
            int wsx = cell.Sub0WorldX + (s % MacroCellHydrologyState.SubAxis);
            int wsz = cell.Sub0WorldZ + (s / MacroCellHydrologyState.SubAxis);
            eco.ResetCellToBaselineIfPresent(wsx, wsz);
        }
    }

    private int ComputeDayOfYearForWorldTime(WorldTimeSeconds worldTime)
    {
        Fraction startDays = WatershedWeatherSamplers.ComputeImmutableStartTotalDays(Weather);
        Fraction totalDays = startDays + worldTime.ToWorldDays();
        long dayFloor = totalDays.FloorToLong();
        return (int)(((dayFloor % 365L) + 365L) % 365L) + 1;
    }

    private int CountCarvedSubCellsInMacro(int cellX, int cellZ)
    {
        int sub0X = WatershedHistoryConstants.MacroToSub0(cellX);
        int sub0Z = WatershedHistoryConstants.MacroToSub0(cellZ);
        int carved = 0;
        for (int lz = 0; lz < MacroCellHydrologyState.SubAxis; lz++)
        {
            int wsz = sub0Z + lz;
            for (int lx = 0; lx < MacroCellHydrologyState.SubAxis; lx++)
            {
                if (MacroWatershed.IsSubCellCarved(sub0X + lx, wsz))
                    carved++;
            }
        }
        return carved;
    }

    private void ApplyPersistedHydraulicStampsForCellLocked(WatershedHydrologyHistory history, MacroCellHydrologyState state)
    {
        if (_playerHydraulicStamps.Count == 0)
            return;

        int sub0X = state.Sub0WorldX;
        int sub0Z = state.Sub0WorldZ;
        List<(int SubX, int SubZ, Meter SillDeltaMeters, AreaM2 DamGapAreaM2)>? matching = null;
        foreach (var kv in _playerHydraulicStamps)
        {
            int lx = kv.Key.SubX - sub0X;
            int lz = kv.Key.SubZ - sub0Z;
            if ((uint)lx < MacroCellHydrologyState.SubAxis && (uint)lz < MacroCellHydrologyState.SubAxis)
            {
                matching ??= new List<(int, int, Meter, AreaM2)>(4);
                matching.Add((kv.Key.SubX, kv.Key.SubZ, kv.Value.SillDeltaMeters, kv.Value.DamGapAreaM2));
            }
        }

        if (matching is null)
            return;

        // Canonical (SubZ, SubX) order guarantees discovery-order-invariant hydraulic replay.
        matching.Sort(static (a, b) =>
        {
            int c = a.SubZ.CompareTo(b.SubZ);
            return c != 0 ? c : a.SubX.CompareTo(b.SubX);
        });

        for (int i = 0; i < matching.Count; i++)
        {
            var m = matching[i];
            history.ApplyPlayerHydraulicEdit(m.SubX, m.SubZ, m.SillDeltaMeters, m.DamGapAreaM2);
        }
    }

    private void EnsureConnectedMacroCellsRegisteredLocked(
        WatershedHydrologyHistory history,
        int targetMacroX,
        int targetMacroZ)
    {
        // Trace strictly upstream sub-cell by sub-cell through MacroWatershedGrid's Priority-Flood + D8
        // drainage graph starting from targetMacro so unrelated neighboring watersheds across ridge divides
        // inside boundary macro cells are never swept into WatershedHistory (strict observer independence).
        const int axis = MacroCellHydrologyState.SubAxis;
        var start = new MacroCellCoord(targetMacroX, targetMacroZ);
        var macroVisited = new HashSet<MacroCellCoord> { start };
        var subVisited = new HashSet<(int SubX, int SubZ)>();
        var subQueue = new Queue<(int SubX, int SubZ)>();

        int startSub0X = WatershedHistoryConstants.MacroToSub0(targetMacroX);
        int startSub0Z = WatershedHistoryConstants.MacroToSub0(targetMacroZ);
        for (int lz = 0; lz < axis; lz++)
        {
            int wsz = startSub0Z + lz;
            for (int lx = 0; lx < axis; lx++)
            {
                int wsx = startSub0X + lx;
                if (subVisited.Add((wsx, wsz)))
                    subQueue.Enqueue((wsx, wsz));
            }
        }

        while (subQueue.Count > 0)
        {
            (int sx, int sz) = subQueue.Dequeue();
            for (int dz = -1; dz <= 1; dz++)
            {
                for (int dx = -1; dx <= 1; dx++)
                {
                    if (dx == 0 && dz == 0) continue;
                    int nx = sx + dx;
                    int nz = sz + dz;
                    if (!MacroWatershed.TryGetSubCellDownstream(nx, nz, out int dnX, out int dnZ)
                        || dnX != sx
                        || dnZ != sz)
                    {
                        continue;
                    }

                    if (!subVisited.Add((nx, nz)))
                        continue;

                    macroVisited.Add(new SubCellCoord(nx, nz).MacroCell);
                    subQueue.Enqueue((nx, nz));
                }
            }
        }

        var discovered = new List<(MacroCellCoord Coord, int CarvedCount)>();
        var refreshCells = new List<(MacroCellCoord Coord, int CarvedCount)>();
        foreach (MacroCellCoord cur in macroVisited)
        {
            if (cur != start && MacroWatershed.GetCellState(cur.CellX, cur.CellZ) != MacroCellState.HydrologyCarved)
                continue;

            int carvedCount = CountCarvedSubCellsInMacro(cur.CellX, cur.CellZ);
            if (!_registeredMacroCarvedCounts.TryGetValue(cur, out int prevCarved))
                discovered.Add((cur, carvedCount));
            else if (carvedCount > prevCarved)
                refreshCells.Add((cur, carvedCount));
        }

        if (discovered.Count == 0 && refreshCells.Count == 0)
            return;

        // Canonical (CellZ, CellX) registration order guarantees discovery-order invariance.
        discovered.Sort(static (a, b) => a.Coord.CompareTo(b.Coord));
        refreshCells.Sort(static (a, b) => a.Coord.CompareTo(b.Coord));

        for (int i = 0; i < discovered.Count; i++)
        {
            MacroCellCoord coord = discovered[i].Coord;
            MacroCellHydrologyState state = BuildMacroCellHydrologyStateLocked(coord.CellX, coord.CellZ, _crossMacroExits);
            history.RegisterCell(state, openWorldBorderExitsByDefault: false);
            _registeredMacroCarvedCounts[coord] = discovered[i].CarvedCount;
            ApplyPersistedHydraulicStampsForCellLocked(history, state);
        }

        List<CrossMacroExitRecord>? rebuiltExits = null;
        for (int i = 0; i < refreshCells.Count; i++)
        {
            MacroCellCoord coord = refreshCells[i].Coord;
            rebuiltExits ??= new List<CrossMacroExitRecord>(16);
            rebuiltExits.Clear();
            MacroCellHydrologyState rebuilt = BuildMacroCellHydrologyStateLocked(coord.CellX, coord.CellZ, rebuiltExits);
            if (history.TryReplaceUninitializedCell(rebuilt, openWorldBorderExitsByDefault: false))
            {
                _crossMacroExits.RemoveAll(r => r.SourceMacro == coord);
                _crossMacroExits.AddRange(rebuiltExits);
                ApplyPersistedHydraulicStampsForCellLocked(history, rebuilt);
            }
            else if (history.TryGetCell(coord, out MacroCellHydrologyState? existing) && existing is not null)
            {
                for (int s = 0; s < MacroCellHydrologyState.SubCount; s++)
                {
                    existing.RefreshUninitializedSubCell(
                        s,
                        rebuilt.BedElevMeters[s],
                        rebuilt.ElevationAslMeters[s],
                        rebuilt.SoilThicknessMeters[s],
                        rebuilt.FractureWeaknessFrac[s],
                        rebuilt.D8Slope[s],
                        in rebuilt.DefaultVegetation[s]);
                }
            }
            _registeredMacroCarvedCounts[coord] = refreshCells[i].CarvedCount;
        }

        // Canonical sort & one-pass compaction of pending cross-macro-cell partition links (eliminates O(N^2) rescans).
        if (_crossMacroExits.Count > 1)
        {
            _crossMacroExits.Sort(static (a, b) =>
            {
                int c = a.SourceMacro.CompareTo(b.SourceMacro);
                if (c != 0) return c;
                c = a.SourcePartitionId.CompareTo(b.SourcePartitionId);
                if (c != 0) return c;
                c = a.SourceExitSubLocalIdx.CompareTo(b.SourceExitSubLocalIdx);
                if (c != 0) return c;
                c = a.TargetMacro.CompareTo(b.TargetMacro);
                return c != 0 ? c : a.TargetLocalIdx.CompareTo(b.TargetLocalIdx);
            });
        }

        int writeIdx = 0;
        for (int i = 0; i < _crossMacroExits.Count; i++)
        {
            CrossMacroExitRecord rec = _crossMacroExits[i];
            if (!history.TryGetCell(rec.SourceMacro, out MacroCellHydrologyState? src) || src is null
                || !history.TryGetCell(rec.TargetMacro, out MacroCellHydrologyState? dst) || dst is null)
            {
                _crossMacroExits[writeIdx++] = rec;
                continue;
            }

            int dstPart = dst.SubToPartitionId[rec.TargetLocalIdx];
            if (WouldCreatePartitionCycle(src, rec.SourcePartitionId, dst, dstPart))
                continue;

            int dstPond = dst.SubToPondIndex[rec.TargetLocalIdx];
            int dstReach = dstPond >= 0 ? -1 : dst.SubToReachId[rec.TargetLocalIdx];
            var link = new SubBasinPartitionLink(
                sourceCell: src,
                sourcePartitionId: rec.SourcePartitionId,
                sourceExitSubLocalIdx: rec.SourceExitSubLocalIdx,
                targetCell: dst,
                targetPartitionId: dstPart,
                targetReachId: dstReach,
                targetPondIndex: dstPond,
                targetReceiveSubLocalIdx: rec.TargetLocalIdx);
            history.ConnectPartitions(in link);
        }
        if (writeIdx < _crossMacroExits.Count)
            _crossMacroExits.RemoveRange(writeIdx, _crossMacroExits.Count - writeIdx);
    }

    private MacroCellHydrologyState BuildMacroCellHydrologyStateLocked(
        int cellX,
        int cellZ,
        List<CrossMacroExitRecord>? outCrossMacroExits = null)
    {
        var state = new MacroCellHydrologyState(cellX, cellZ);
        int sub0X = state.Sub0WorldX;
        int sub0Z = state.Sub0WorldZ;
        const int axis = MacroCellHydrologyState.SubAxis;
        const int count = MacroCellHydrologyState.SubCount;

        var rawBedArr = new Meter[count];
        var filledElev = new Meter[count];
        var lakeDepth = new Meter[count];
        var lakeSurf = new Meter[count];
        var exitTargetMacro = new MacroCellCoord[count];
        var exitTargetLocal = new int[count];
        var hasCrossExit = new bool[count];

        for (int lz = 0; lz < axis; lz++)
        {
            int wsz = sub0Z + lz;
            Meter wz = WatershedHistoryConstants.SubToWorldCenterMeters(wsz);
            for (int lx = 0; lx < axis; lx++)
            {
                int wsx = sub0X + lx;
                Meter wx = WatershedHistoryConstants.SubToWorldCenterMeters(wsx);
                int s = lz * axis + lx;

                bool carved = MacroWatershed.IsSubCellCarved(wsx, wsz);
                Meter rawBed = carved ? MacroWatershed.GetSubCellRawBedElevMeters(wsx, wsz) : RawElevationAt(wx, wz);
                Meter filled = carved ? MacroWatershed.GetSubCellFilledSurfaceElevMeters(wsx, wsz) : rawBed;
                if (filled < rawBed) filled = rawBed;

                rawBedArr[s] = rawBed;
                filledElev[s] = filled;
                lakeDepth[s] = carved ? MacroWatershed.GetSubCellLakeDepthMeters(wsx, wsz) : Meter.Zero;
                lakeSurf[s] = carved ? MacroWatershed.GetSubCellLakeSurfaceElevMeters(wsx, wsz) : filled;

                state.BedElevMeters[s] = rawBed;
                state.ElevationAslMeters[s] = Geology.SampleEffectiveAslMeters(rawBed);
            }
        }

        Fraction subSpan = WatershedHistoryConstants.SubCellSizeMeters.Meters();
        Fraction invSubSpanSq = Fraction.One / (subSpan * subSpan);
        for (int lz = 0; lz < axis; lz++)
        {
            int wsz = sub0Z + lz;
            Meter wz = WatershedHistoryConstants.SubToWorldCenterMeters(wsz);
            int lz0 = lz > 0 ? lz - 1 : lz;
            int lz1 = lz < axis - 1 ? lz + 1 : lz;
            Fraction dzSpan = subSpan * Fraction.Of(Math.Max(1, lz1 - lz0));

            for (int lx = 0; lx < axis; lx++)
            {
                int wsx = sub0X + lx;
                Meter wx = WatershedHistoryConstants.SubToWorldCenterMeters(wsx);
                int s = lz * axis + lx;
                int lx0 = lx > 0 ? lx - 1 : lx;
                int lx1 = lx < axis - 1 ? lx + 1 : lx;
                Fraction dxSpan = subSpan * Fraction.Of(Math.Max(1, lx1 - lx0));

                Fraction hC = rawBedArr[s].Meters();
                Fraction hXm = rawBedArr[lz * axis + lx0].Meters();
                Fraction hXp = rawBedArr[lz * axis + lx1].Meters();
                Fraction hZm = rawBedArr[lz0 * axis + lx].Meters();
                Fraction hZp = rawBedArr[lz1 * axis + lx].Meters();

                Fraction dhdx = (hXp - hXm) / dxSpan;
                Fraction dhdz = (hZp - hZm) / dzSpan;
                Fraction laplacian = (hXp + hXm + hZp + hZm - Fraction.Of(4.0) * hC) * invSubSpanSq;
                Fraction slopeMag = (dhdx * dhdx + dhdz * dhdz).Sqrt();
                Fraction northness = dhdz / (dhdx * dhdx + dhdz * dhdz + Fraction.Of(0.04)).Sqrt();

                RockiesGeologySample geo = Geology.SampleAtPrecomputedSurface(
                    wx, wz, rawBedArr[s], slopeMag, laplacian, northness);
                state.SoilThicknessMeters[s] = geo.RegolithSoilThicknessMeters;
                state.FractureWeaknessFrac[s] = MacroWatershed.IsSubCellCarved(wsx, wsz)
                    ? MacroWatershed.GetSubCellFractureWeaknessFrac(wsx, wsz)
                    : geo.FractureWeaknessFrac;

                Fraction invLen = Fraction.One / (dhdx * dhdx + dhdz * dhdz + Fraction.One).Sqrt();
                state.NormalXFrac[s] = -dhdx * invLen;
                state.NormalYFrac[s] = invLen;
                state.NormalZFrac[s] = -dhdz * invLen;

                // Deterministic Peet-zonation default canopy coupling aligned 1:1 with EquilibriumCanopyProfile.
                EquilibriumCanopyProfile prof = GetOrComputeEquilibriumCanopyProfile(wsx, wsz);
                state.DefaultVegetation[s] = EvaluateCouplingFromProfile(in prof, Fraction.Of(121.0), prof.EquilSoilSaturationFrac);
            }
        }

        // Compute steepest-descent D8 downstream links with canonical (worldSubZ, worldSubX) tie-breaking.
        int[] dx8 = { 1, 1, 0, -1, -1, -1, 0, 1 };
        int[] dz8 = { 0, 1, 1, 1, 0, -1, -1, -1 };
        Fraction orthoDist = WatershedHistoryConstants.SubCellSizeMeters.Meters();
        Fraction diagDist = orthoDist * F2.Sqrt();

        for (int lz = 0; lz < axis; lz++)
        {
            int wsz = sub0Z + lz;
            for (int lx = 0; lx < axis; lx++)
            {
                int wsx = sub0X + lx;
                int s = lz * axis + lx;
                Fraction hereElev = filledElev[s].Meters();
                Fraction bestSlope = Fraction.Zero;
                int bestDir = -1;
                int bestNbX = 0;
                int bestNbZ = 0;

                if (MacroWatershed.TryGetSubCellDownstream(wsx, wsz, out int dnWsx, out int dnWsz))
                {
                    int dx = dnWsx - wsx;
                    int dz = dnWsz - wsz;
                    Fraction dist = (dx != 0 && dz != 0) ? diagDist : orthoDist;
                    int nlx = lx + dx;
                    int nlz = lz + dz;
                    Fraction drop;
                    if ((uint)nlx < axis && (uint)nlz < axis)
                    {
                        drop = hereElev - filledElev[nlz * axis + nlx].Meters();
                        state.D8DownstreamLocalIdx[s] = nlz * axis + nlx;
                    }
                    else
                    {
                        Fraction nbRawElev = RawElevationAt(
                            WatershedHistoryConstants.SubToWorldCenterMeters(dnWsx),
                            WatershedHistoryConstants.SubToWorldCenterMeters(dnWsz)).Meters();
                        drop = rawBedArr[s].Meters() - nbRawElev;
                        state.D8DownstreamLocalIdx[s] = -1;
                        state.IsSubsurfaceBorderExit[s] = true;
                        var nbSub = new SubCellCoord(dnWsx, dnWsz);
                        exitTargetMacro[s] = nbSub.MacroCell;
                        exitTargetLocal[s] = nbSub.LocalSubIndex;
                        hasCrossExit[s] = true;
                    }

                    state.D8Slope[s] = ChannelSlope.Ratio(Fraction.Max(Fraction.Of(0.001), drop / dist));
                    continue;
                }

                for (int d = 0; d < 8; d++)
                {
                    int nlx = lx + dx8[d];
                    int nlz = lz + dz8[d];
                    int nwsx = wsx + dx8[d];
                    int nwsz = wsz + dz8[d];
                    if (!MacroWatershed.IsSubCellCarved(wsx, wsz) && MacroWatershed.IsSubCellCarved(nwsx, nwsz))
                        continue;
                    Fraction drop;
                    if ((uint)nlx < axis && (uint)nlz < axis)
                    {
                        drop = hereElev - filledElev[nlz * axis + nlx].Meters();
                    }
                    else
                    {
                        // Symmetric raw-terrain border comparison guarantees discovery-order-invariant macro links.
                        Fraction nbRawElev = RawElevationAt(
                            WatershedHistoryConstants.SubToWorldCenterMeters(nwsx),
                            WatershedHistoryConstants.SubToWorldCenterMeters(nwsz)).Meters();
                        drop = rawBedArr[s].Meters() - nbRawElev;
                    }

                    if (drop <= Fraction.Zero)
                        continue;

                    Fraction dist = (dx8[d] != 0 && dz8[d] != 0) ? diagDist : orthoDist;
                    Fraction slp = drop / dist;
                    bool better = bestDir < 0 || slp > bestSlope
                        || (slp == bestSlope && (nwsz < bestNbZ || (nwsz == bestNbZ && nwsx < bestNbX)));
                    if (better)
                    {
                        bestSlope = slp;
                        bestDir = d;
                        bestNbX = nwsx;
                        bestNbZ = nwsz;
                    }
                }

                if (bestDir >= 0)
                {
                    state.D8Slope[s] = ChannelSlope.Ratio(Fraction.Max(Fraction.Of(0.001), bestSlope));
                    int nlx = lx + dx8[bestDir];
                    int nlz = lz + dz8[bestDir];
                    if ((uint)nlx < axis && (uint)nlz < axis)
                    {
                        state.D8DownstreamLocalIdx[s] = nlz * axis + nlx;
                    }
                    else
                    {
                        state.D8DownstreamLocalIdx[s] = -1;
                        state.IsSubsurfaceBorderExit[s] = true;
                        var nbSub = new SubCellCoord(bestNbX, bestNbZ);
                        exitTargetMacro[s] = nbSub.MacroCell;
                        exitTargetLocal[s] = nbSub.LocalSubIndex;
                        hasCrossExit[s] = true;
                    }
                }
                else
                {
                    state.D8DownstreamLocalIdx[s] = -1;
                    state.D8Slope[s] = ChannelSlope.Ratio(Fraction.Of(0.005));
                    state.IsSubsurfaceBorderExit[s] = true;
                }
            }
        }

        // Partition sub-cells by terminal intra-cell outlet (strictly disjoint D8 sub-basins).
        var terminalForSub = new int[count];
        var traceMark = new int[count];
        int traceId = 0;
        for (int s = 0; s < count; s++)
        {
            traceId++;
            int cur = s;
            while (true)
            {
                traceMark[cur] = traceId;
                int ds = state.D8DownstreamLocalIdx[cur];
                if (ds < 0 || ds == cur || traceMark[ds] == traceId)
                {
                    if (ds >= 0 && traceMark[ds] == traceId)
                    {
                        state.D8DownstreamLocalIdx[cur] = -1;
                        state.IsSubsurfaceBorderExit[cur] = true;
                    }
                    terminalForSub[s] = cur;
                    break;
                }
                cur = ds;
            }
        }

        var distinctTerminals = new List<int>(32);
        var terminalToPart = new Dictionary<int, int>();
        for (int s = 0; s < count; s++)
        {
            int term = terminalForSub[s];
            if (!terminalToPart.ContainsKey(term))
            {
                terminalToPart[term] = -1;
                distinctTerminals.Add(term);
            }
        }
        distinctTerminals.Sort();
        for (int p = 0; p < distinctTerminals.Count; p++)
            terminalToPart[distinctTerminals[p]] = p;

        int partCount = distinctTerminals.Count;
        var partSubCounts = new int[partCount];
        var partSlopeSum = new Fraction[partCount];
        var partLakeCount = new int[partCount];
        var partLakeMinBed = new Meter[partCount];
        var partLakeMaxSill = new Meter[partCount];
        var partLakeAslSum = new Fraction[partCount];
        for (int p = 0; p < partCount; p++)
        {
            partLakeMinBed[p] = Meter.Meters(FMaxElev);
            partLakeMaxSill[p] = Meter.Zero;
        }

        for (int s = 0; s < count; s++)
        {
            int p = terminalToPart[terminalForSub[s]];
            state.SubToPartitionId[s] = p;
            partSubCounts[p]++;
            partSlopeSum[p] = partSlopeSum[p] + state.D8Slope[s].RiseOverRun();

            if (lakeDepth[s] > Meter.Create(0.05))
            {
                partLakeCount[p]++;
                if (state.BedElevMeters[s] < partLakeMinBed[p])
                    partLakeMinBed[p] = state.BedElevMeters[s];
                if (lakeSurf[s] > partLakeMaxSill[p])
                    partLakeMaxSill[p] = lakeSurf[s];
                partLakeAslSum[p] = partLakeAslSum[p] + state.ElevationAslMeters[s].Meters();
            }
        }

        var reaches = new List<ChannelReachState>(partCount);
        var ponds = new List<BasinStageStorageState>();

        for (int p = 0; p < partCount; p++)
        {
            int term = distinctTerminals[p];
            int nSub = partSubCounts[p];
            Fraction meanSlp = (partSlopeSum[p] / Fraction.Of(Math.Max(1, nSub))).LimitTo(Fraction.Of(0.002), Fraction.Of(0.35));
            Meter reachLen = Meter.Max(
                WatershedHistoryConstants.SubCellSizeMeters,
                WatershedHistoryConstants.SubCellSizeMeters * Fraction.Of(nSub).Sqrt());

            if (partLakeCount[p] > 0)
            {
                int pondIdx = ponds.Count;
                Meter bedElev = partLakeMinBed[p];
                Meter sillElev = Meter.Max(bedElev + Meter.Create(0.50), partLakeMaxSill[p]);
                AreaM2 baseArea = WatershedHistoryConstants.SubCellAreaM2 * (Fraction.Of(partLakeCount[p]) * Fraction.Of(0.65));
                AreaM2 rimArea = WatershedHistoryConstants.SubCellAreaM2 * (Fraction.Of(partLakeCount[p]) * Fraction.Of(1.15));
                Meter meanAsl = Meter.Meters(partLakeAslSum[p] / Fraction.Of(partLakeCount[p]));

                var pond = new BasinStageStorageState(
                    partitionId: p,
                    bedElevMeters: bedElev,
                    baseSillElevMeters: sillElev,
                    sillWidthMeters: Meter.Create(4.0),
                    baseAreaM2: baseArea,
                    rimAreaM2: rimArea,
                    elevationAslMeters: meanAsl,
                    spillTargetReachId: -1,
                    exitSubCellLocalIdx: term);
                // Anchor pond slightly below rim at USGS Oct-1 autumn baseflow so spring snowmelt visibly fills & spills.
                Meter initStage = bedElev + (sillElev - bedElev) * Fraction.Of(0.75);
                pond.InitialVolume = pond.VolumeAtStage(initStage);
                pond.ResetVolatile();
                ponds.Add(pond);

                int reachId = -1;
                if (nSub > partLakeCount[p])
                {
                    reachId = reaches.Count;
                    reaches.Add(new ChannelReachState(
                        reachId: reachId,
                        partitionId: p,
                        lengthMeters: reachLen,
                        bedSlope: ChannelSlope.Ratio(meanSlp),
                        downstreamReachId: -1,
                        drainsToPond: true,
                        pondIndex: pondIdx,
                        exitSubCellLocalIdx: -1));
                }

                for (int s = 0; s < count; s++)
                {
                    if (state.SubToPartitionId[s] != p) continue;
                    if (lakeDepth[s] > Meter.Create(0.05))
                    {
                        state.IsPondSubCell[s] = true;
                        state.SubToPondIndex[s] = pondIdx;
                        state.SubToReachId[s] = -1;
                    }
                    else if (reachId >= 0)
                    {
                        state.SubToReachId[s] = reachId;
                    }
                    else
                    {
                        state.SubToPondIndex[s] = pondIdx;
                    }
                }
            }
            else
            {
                int reachId = reaches.Count;
                reaches.Add(new ChannelReachState(
                    reachId: reachId,
                    partitionId: p,
                    lengthMeters: reachLen,
                    bedSlope: ChannelSlope.Ratio(meanSlp),
                    downstreamReachId: -1,
                    drainsToPond: false,
                    pondIndex: -1,
                    exitSubCellLocalIdx: term));

                for (int s = 0; s < count; s++)
                {
                    if (state.SubToPartitionId[s] == p)
                        state.SubToReachId[s] = reachId;
                }
            }

            if (outCrossMacroExits is not null && hasCrossExit[term])
            {
                outCrossMacroExits.Add(new CrossMacroExitRecord(
                    sourceMacro: state.Coord,
                    sourcePartitionId: p,
                    sourceExitSubLocalIdx: term,
                    targetMacro: exitTargetMacro[term],
                    targetLocalIdx: exitTargetLocal[term]));
            }
        }

        state.Reaches = reaches.ToArray();
        state.Ponds = ponds.ToArray();
        return state;
    }

    private static bool WouldCreatePartitionCycle(
        MacroCellHydrologyState sourceCell,
        int sourcePart,
        MacroCellHydrologyState targetCell,
        int targetPart)
    {
        if (ReferenceEquals(sourceCell, targetCell) && sourcePart == targetPart)
            return true;

        var visited = new HashSet<(MacroCellHydrologyState Cell, int Part)>();
        var stack = new Stack<(MacroCellHydrologyState Cell, int Part)>();
        stack.Push((sourceCell, sourcePart));
        visited.Add((sourceCell, sourcePart));

        while (stack.Count > 0)
        {
            var cur = stack.Pop();
            IReadOnlyList<SubBasinPartitionLink> incoming = cur.Cell.GetPartitionIncomingLinks(cur.Part);
            for (int i = 0; i < incoming.Count; i++)
            {
                var up = (incoming[i].SourceCell, incoming[i].SourcePartitionId);
                if (ReferenceEquals(up.SourceCell, targetCell) && up.SourcePartitionId == targetPart)
                    return true;
                if (visited.Add(up))
                    stack.Push(up);
            }
        }
        return false;
    }

    private static int CountUpstreamPartitionSubCells(MacroCellHydrologyState targetCell, int targetPart)
    {
        var visited = new HashSet<(MacroCellHydrologyState Cell, int Part)>();
        var stack = new Stack<(MacroCellHydrologyState Cell, int Part)>();
        stack.Push((targetCell, targetPart));
        visited.Add((targetCell, targetPart));
        int total = 0;

        while (stack.Count > 0)
        {
            var cur = stack.Pop();
            total += cur.Cell.GetPartitionSubCellCount(cur.Part);
            IReadOnlyList<SubBasinPartitionLink> incoming = cur.Cell.GetPartitionIncomingLinks(cur.Part);
            for (int i = 0; i < incoming.Count; i++)
            {
                var up = (incoming[i].SourceCell, incoming[i].SourcePartitionId);
                if (visited.Add(up))
                    stack.Push(up);
            }
        }
        return Math.Max(1, total);
    }

    public WaterSample SampleStaticWater(Meter XMeters, Meter ZMeters)
    {
        SampleStaticCell(XMeters, ZMeters, out _, out WaterSample hydroSample);
        return hydroSample;
    }

    private WaterSample SampleBaselineStaticWater(Meter xMeters, Meter zMeters)
    {
        SampleStaticCellCore(xMeters, zMeters, useLiveWatershedStage: false, out _, out WaterSample hydroSample);
        return hydroSample;
    }

    /// <summary>
    /// Resolves the authoritative live watershed discharge ratio <c>Q(reach, t) / Q_ref</c>
    /// shared identically by far cells (<see cref="WaterAt"/> / <see cref="SampleStaticCell"/>)
    /// and near 2D <see cref="DynamicWaterField"/> blocks.
    /// </summary>
    internal Fraction SampleAuthoritativeFlowScaleFrac(Meter xMeters, Meter zMeters)
    {
        if (DynamicWater.HasExplicitSeasonalFlowScale)
            return DynamicWater.SeasonalFlowScaleFrac;

        if (_attachedWeather is { } weather && _watershedHistory is not null)
        {
            if (TrySampleInitializedWatershedFlowScaleFast(xMeters, zMeters, weather, out Fraction fastScale))
                return fastScale;

            // Deterministically catch up cold watershed sub-cells so static far/mid water meshes
            // and freshly woken 2D DynamicWater blocks agree 1:1 with zero arrival depth jump.
            AdvanceWatershedAndEcohydrologyTo(
                xMeters, zMeters,
                WorldTimeSeconds.Seconds(weather.SimTimeSeconds.Seconds()),
                materializeTargetEcoCell: false);
            return SampleWatershedFlowScaleFrac(xMeters, zMeters);
        }

        if (_watershedHistory is not null)
            return SampleWatershedFlowScaleFrac(xMeters, zMeters);
        return Fraction.One;
    }

    private bool TrySampleInitializedWatershedFlowScaleFast(
        Meter xMeters,
        Meter zMeters,
        RockiesWeatherModel weather,
        out Fraction flowScaleFrac)
    {
        WatershedHydrologyHistory? history = _watershedHistory;
        if (history is null || weather.ResetRevision != _watershedWeatherResetRevision)
        {
            flowScaleFrac = Fraction.One;
            return false;
        }

        Fraction subSpan = WatershedHistoryConstants.SubCellSizeMeters.Meters();
        Fraction fx = xMeters.Meters() / subSpan - F0_5;
        Fraction fz = zMeters.Meters() / subSpan - F0_5;
        int sx0 = fx.FloorToInt();
        int sz0 = fz.FloorToInt();
        Fraction tx = fx - Fraction.Of(sx0);
        Fraction tz = fz - Fraction.Of(sz0);

        Fraction qFloor = Fraction.Of(0.005);
        Fraction sumScale = Fraction.Zero;
        Fraction sumW = Fraction.Zero;
        for (int dz = 0; dz <= 1; dz++)
        {
            Fraction wz = dz == 0 ? (Fraction.One - tz) : tz;
            if (wz <= Fraction.Zero)
                continue;
            int sz = sz0 + dz;
            for (int dx = 0; dx <= 1; dx++)
            {
                Fraction wx = dx == 0 ? (Fraction.One - tx) : tx;
                if (wx <= Fraction.Zero)
                    continue;
                int sx = sx0 + dx;
                var sc = new SubCellCoord(sx, sz);
                if (!TryGetMacroReadSnapshot(history, sc.MacroCell, out MacroCellHydrologyReadSnapshot? snap)
                    || snap is null
                    || !snap.IsInitialized[sc.LocalSubIndex])
                {
                    flowScaleFrac = Fraction.One;
                    return false;
                }

                Fraction w = wx * wz * (snap.MacroDischargeM3PerSec[sc.LocalSubIndex] + qFloor);
                sumScale = sumScale + snap.FlowScaleFrac[sc.LocalSubIndex] * w;
                sumW = sumW + w;
            }
        }

        if (sumW > Fraction.Zero)
        {
            flowScaleFrac = sumScale / sumW;
            return true;
        }

        flowScaleFrac = Fraction.One;
        return false;
    }

    /// <summary>Single-pass static terrain elevation and authoritative watershed hydrology readout without 2D dynamic overrides.</summary>
    internal void SampleStaticCell(Meter XMeters, Meter ZMeters, out Meter staticBedMeters, out WaterSample hydroSample)
        => SampleStaticCellCore(XMeters, ZMeters, useLiveWatershedStage: true, out staticBedMeters, out hydroSample);

    private void SampleStaticCellCore(
        Meter XMeters,
        Meter ZMeters,
        bool useLiveWatershedStage,
        out Meter staticBedMeters,
        out WaterSample hydroSample)
    {
        Fraction flowScale = useLiveWatershedStage ? SampleAuthoritativeFlowScaleFrac(XMeters, ZMeters) : Fraction.One;
        LocalFluvialSample fluvial = LocalFluvialErosion.SampleAtFastHydrology(XMeters, ZMeters, flowScale);
        staticBedMeters = fluvial.SurfaceElevMeters;
        Meter macroDelta = SampleMacroCarveOffsetMeters(XMeters, ZMeters);

        bool hasLake = Hydrology.TrySampleStandingLakeAt(
            XMeters, ZMeters, staticBedMeters, macroDelta, fluvial.BedCarveMeters,
            out WaterSample lakeSample, out Fraction lakeShoreWetness);

        bool hasLocalPond = false;
        bool isPlayerImpoundment = false;
        Meter livePondStageM = Meter.Zero;
        if (useLiveWatershedStage
            && _watershedHistory is not null
            && TrySampleLocalWatershedPondStageMeters(XMeters, ZMeters, out livePondStageM, out isPlayerImpoundment)
            && livePondStageM > Meter.Zero)
        {
            hasLocalPond = true;
        }

        if (hasLake && (!fluvial.IsSubmerged || lakeSample.WaterSurfaceMeters >= fluvial.WaterSurfaceMeters - Meter.Create(0.25)))
        {
            if (hasLocalPond && !isPlayerImpoundment
                && lakeSample.Kind is WaterKind.Lake or WaterKind.Tarn
                && (livePondStageM - lakeSample.WaterSurfaceMeters).Abs() <= Meter.Create(4.0))
            {
                Meter liveLakeDepth = Meter.Max(Meter.Zero, livePondStageM - staticBedMeters);
                if (liveLakeDepth > Meter.Create(0.001))
                {
                    hydroSample = new WaterSample(
                        lakeSample.Kind,
                        livePondStageM,
                        liveLakeDepth,
                        lakeSample.ChannelWidthMeters,
                        lakeSample.BedCarveMeters,
                        SpeedMps.Zero,
                        DischargeM3PerSec.Zero,
                        Fraction.Zero,
                        Fraction.Zero,
                        Fraction.One,
                        ChannelSlope.Zero,
                        FroudeNumber.Zero);
                    return;
                }
            }

            hydroSample = lakeSample;
            return;
        }

        WaterSample streamOrDry = LocalFluvialErosion.ToWaterSample(in fluvial, staticBedMeters);

        if (hasLocalPond
            && isPlayerImpoundment
            && (streamOrDry.IsSubmerged || streamOrDry.BedCarveMeters > Meter.Create(0.05))
            && staticBedMeters < livePondStageM
            && livePondStageM - staticBedMeters <= Meter.Create(3.5))
        {
            Meter impDepth = livePondStageM - staticBedMeters;
            if (impDepth > streamOrDry.WaterDepthMeters)
            {
                hydroSample = new WaterSample(
                    WaterKind.Tarn,
                    livePondStageM,
                    impDepth,
                    Meter.Max(streamOrDry.ChannelWidthMeters, Meter.Create(4.0)),
                    streamOrDry.BedCarveMeters,
                    SpeedMps.Zero,
                    streamOrDry.DischargeM3PerSec,
                    Fraction.Zero,
                    Fraction.Zero,
                    Fraction.One,
                    ChannelSlope.Zero,
                    FroudeNumber.Zero);
                return;
            }
        }

        if (!streamOrDry.IsSubmerged && lakeShoreWetness > streamOrDry.WetnessFrac)
        {
            hydroSample = new WaterSample(
                WaterKind.None,
                streamOrDry.WaterSurfaceMeters,
                Meter.Zero,
                Meter.Zero,
                streamOrDry.BedCarveMeters,
                SpeedMps.Zero,
                DischargeM3PerSec.Zero,
                Fraction.Zero,
                Fraction.Zero,
                lakeShoreWetness,
                ChannelSlope.Zero,
                FroudeNumber.Zero);
            return;
        }

        hydroSample = streamOrDry;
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
    /// Returns true when a circular footprint at (X, Z) clears active flowing channels,
    /// carved stream beds, and wet riparian margins.
    /// </summary>
    public bool IsClearOfFluvialChannel(Meter xMeters, Meter zMeters, Meter footprintRadiusMeters)
    {
        Fraction r = footprintRadiusMeters.Meters().LimitTo(Fraction.Zero, FMaxElev);
        WaterSample ws = WaterAt(xMeters, zMeters);
        return IsClearOfFluvialChannelWithSample(xMeters, zMeters, in ws, r);
    }

    private bool IsClearOfFluvialChannelWithSample(Meter xMeters, Meter zMeters, in WaterSample ws, Fraction footprintRadiusFrac)
    {
        if (ws.IsSubmerged
            || ws.BedCarveMeters > FFluvialClearanceMaxCarveMeters
            || ws.WetnessFrac > FFluvialClearanceMaxWetnessFrac)
        {
            return false;
        }

        Meter searchRadius = Meter.Meters(F16 + footprintRadiusFrac);
        NearestStreamSample nearest = Hydrology.FindNearestStream(xMeters, zMeters, searchRadius);
        if (!nearest.Found)
            return true;

        Fraction halfW = (nearest.ChannelWidthMeters.Meters() * F0_5)
            .Max(HydrologyField.MinResolvableBedHalfWidthFraction);
        Fraction minClearance = halfW * FFluvialClearanceWidthMult + footprintRadiusFrac;
        return nearest.DistanceMeters.Meters() >= minClearance;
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
        SampleStaticCell(xMeters, zMeters, out Meter staticBedM, out WaterSample staticWater);
        Fraction h = staticBedM.Meters();
        if (DynamicWater.HasBedEdits)
            h = (h + DynamicWater.SampleBedDeltaMeters(xMeters, zMeters).Meters()).LimitTo(MinElevationMeters, FMaxElev);
        heightMeters = h;
        water = (DynamicWater.HasActiveBlocks && DynamicWater.TrySampleWater(xMeters, zMeters, out WaterSample dynSample))
            ? dynSample
            : staticWater;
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
        if (water.IsSubmerged || water.WetnessFrac > F0_32)
        {
            if (IsWetBankGravelElev(h) || water.Kind is WaterKind.Creek or WaterKind.Rill or WaterKind.River)
                return "gravel";
            (Fraction dhdxW, Fraction dhdzW) = SampleGradient(x, z, GradientCoarseStepMeters);
            Fraction slopePctW = (dhdxW * dhdxW + dhdzW * dhdzW).Sqrt() * F100;
            if (slopePctW >= F9)
                return "gravel";
            if (!water.IsSubmerged && water.WetnessFrac < F0_82 && slopePctW < F14)
                return "sand";
            return "mud";
        }
        Fraction distFromChannel = Fraction.Zero;
        if (!IsTrueScaleRockies)
        {
            (Fraction wx, Fraction wz) = DomainWarp(x, z);
            distFromChannel = SampleChannelDistance(wx, wz);
        }
        (Fraction dhdx, Fraction dhdz) = SampleGradient(x, z, GradientCoarseStepMeters);
        Fraction slope = (dhdx * dhdx + dhdz * dhdz).Sqrt();
        Fraction slopePct = slope * F100;
        Fraction northFacing = slope > F0_02 ? dhdz / slope : Fraction.Zero;

        Fraction trailWave = (Fbm2(x * F0_0035 + F2_4, z * F0_0035 - F6_1, _seedTrail) - F0_5).Abs();
        bool onTrailCandidate = trailWave < F0_0024
            && IsElevationInTrailBand(h)
            && slopePct < TrailMaxSlopePct;
        bool needFineRockCheck = IsTrueScaleRockies
            ? Geology.SampleEffectiveAslMeters(Meter.Meters(h)) >= TrueRockiesAlpineFineLowAslMeters
            : h >= F70;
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
        return ClassifySurface(xMeters, zMeters, x, z, h, slopePct, localSlopePct, effective1mSlopePct, northFacing, distFromChannel, in water);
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

    internal Fraction SampleRawHeightFraction(Fraction x, Fraction z)
        => SampleRawHeight(x, z);

    /// <summary>Exact geological elevation at integer-metre lattice coordinates (used by macro-tile grid &amp; rim sweeps).</summary>
    internal Fraction SampleRawHeightAtGridMeters(int xMeters, int zMeters)
        => SampleRawHeight(Fraction.Of(xMeters), Fraction.Of(zMeters));

    private (Fraction DhDx, Fraction DhDz) SampleGradient(Fraction x, Fraction z, Fraction stepMeters)
    {
        Fraction hx1 = SampleHeight(x + stepMeters, z);
        Fraction hx0 = SampleHeight(x - stepMeters, z);
        Fraction hz1 = SampleHeight(x, z + stepMeters);
        Fraction hz0 = SampleHeight(x, z - stepMeters);
        Fraction twoStep = F2 * stepMeters;
        return ((hx1 - hx0) / twoStep, (hz1 - hz0) / twoStep);
    }

    private (Fraction Wx, Fraction Wz) DomainWarp(Fraction x, Fraction z)
    {
        Fraction xWarp = x * DomainWarpFreqPerMeter;
        Fraction zWarp = z * DomainWarpFreqPerMeter;
        Fraction warpX = (Fbm2(xWarp, zWarp, _seedWarpX) - F0_5) * DomainWarpAmpMeters;
        Fraction warpZ = (Fbm2(xWarp + F19_3, zWarp - F11_7, _seedWarpZ) - F0_5) * DomainWarpAmpMeters;
        return (x + warpX, z + warpZ);
    }

    private Fraction WorleyEdgeDist(Fraction x, Fraction z, Fraction cellMeters, int seed, out Fraction peakHeightScale)
    {
        Fraction gx = x / cellMeters;
        Fraction gz = z / cellMeters;
        int ix = gx.FloorToInt();
        int iz = gz.FloorToInt();
        Fraction d1Sq = FMaxElev;
        Fraction d2Sq = FMaxElev;
        long bestCx = ix;
        long bestCz = iz;
        for (int dz = -1; dz <= 1; dz++)
        {
            long cz = (long)iz + dz;
            for (int dx = -1; dx <= 1; dx++)
            {
                long cx = (long)ix + dx;
                Fraction px = Fraction.Of(cx) + F0_20 + F0_60 * Fraction.Of(Hash01Raw(cx, cz, seed));
                Fraction pz = Fraction.Of(cz) + F0_20 + F0_60 * Fraction.Of(Hash01Raw(cx, cz, seed + 19));
                Fraction ddx = gx - px;
                Fraction ddz = gz - pz;
                Fraction distSq = ddx * ddx + ddz * ddz;
                if (distSq < d1Sq)
                {
                    d2Sq = d1Sq;
                    d1Sq = distSq;
                    bestCx = cx;
                    bestCz = cz;
                }
                else if (distSq < d2Sq)
                {
                    d2Sq = distSq;
                }
            }
        }
        peakHeightScale = F0_62 + F0_38 * Fraction.Of(Hash01Raw(bestCx, bestCz, seed + 43));
        return d2Sq.Sqrt() - d1Sq.Sqrt();
    }

    private Fraction SampleChannelDistance(Fraction wx, Fraction wz)
    {
        Fraction uCoord = wx * F0_62 + wz * F0_78 + TrunkCanyonPhaseOffsetMeters;
        Fraction trunkFactor = F0_5 - F0_5 * (uCoord * TrunkCanyonWaveFreqRadPerMeter).Cos();
        Fraction vMajor = WorleyEdgeDist(wx + MajorValleyOffsetXMeters, wz - MajorValleyOffsetZMeters, MajorValleyCellMeters, _seedValley, out _);
        return (trunkFactor * F1_5).Min(vMajor);
    }

    private Fraction SampleStaticHeight(Fraction x, Fraction z)
        => LocalFluvialErosion.SampleErodedElevationMeters(Meter.Meters(x), Meter.Meters(z)).Meters();

    private Fraction SampleHeight(Fraction x, Fraction z)
    {
        Fraction h = SampleStaticHeight(x, z);
        if (DynamicWater.HasBedEdits)
        {
            Fraction delta = DynamicWater.SampleBedDeltaMeters(Meter.Meters(x), Meter.Meters(z)).Meters();
            h = (h + delta).LimitTo(MinElevationMeters, FMaxElev);
        }
        return h;
    }

    private Fraction SampleRawHeight(Fraction x, Fraction z)
    {
        if (VoronoiTerrain is { } voronoi)
            return voronoi.SampleLocalElevationMeters(Meter.Meters(x), Meter.Meters(z)).Meters().LimitTo(Fraction.One, FMaxElev);

        (Fraction wx, Fraction wz) = DomainWarp(x, z);

        Fraction uCoord = wx * F0_62 + wz * F0_78 + TrunkCanyonPhaseOffsetMeters;
        Fraction vCoord = wx * -F0_78 + wz * F0_62;
        Fraction trunkFactor = F0_5 - F0_5 * (uCoord * TrunkCanyonWaveFreqRadPerMeter).Cos();

        Fraction vMajor = WorleyEdgeDist(wx + MajorValleyOffsetXMeters, wz - MajorValleyOffsetZMeters, MajorValleyCellMeters, _seedValley, out Fraction peakScale);
        Fraction vTrib = WorleyEdgeDist(wx - TributaryValleyOffsetXMeters, wz + TributaryValleyOffsetZMeters, TributaryValleyCellMeters, _seedValley + 77, out _);

        Fraction uMajor = ModelMath.SmoothStep(Fraction.Zero, F0_72, vMajor);
        Fraction uTrib = ModelMath.SmoothStep(Fraction.Zero, F0_55, vTrib);
        Fraction canyonWall = ModelMath.SmoothStep(F0_012, F0_24, trunkFactor);
        Fraction distFromChannel = (trunkFactor * F1_5).Min(vMajor);

        Fraction massif = uMajor.Pow(F1_25) * (F0_46 + F0_54 * uTrib.Pow(F1_15)) * canyonWall * peakScale;

        Fraction r1 = RidgeOctave(wx * F0_0026 + F7_1, wz * F0_0026 - F3_4, _seedRidge + 17);
        Fraction r2 = RidgeOctave(wx * F0_0062 - F4_2, wz * F0_0062 + F9_8, _seedRidge + 31);
        Fraction ridgeDetail = F0_72 + F0_22 * r1 + F0_06 * r2;

        Fraction alongWave = F0_5 + F0_5 * (vCoord * TrunkAlongValleyFreqPerMeter + F1_1).Sin();
        Fraction trunkFloor = TrunkFloorMinElevMeters + TrunkFloorWaveAmpMeters * alongWave;
        Fraction valleyBase = trunkFloor + TrunkValleyRiseMeters * trunkFactor.Pow(F0_88)
            + MajorValleyBenchMeters * ModelMath.SmoothStep(Fraction.Zero, F0_45, vMajor) * (F0_35 + F0_65 * uTrib) * canyonWall;
        Fraction massifScale = Fraction.One;
        Fraction outerProminence = Fraction.Zero;
        if (TopographyProfile == TerrainTopographyProfile.ContinentalDivideSpine)
        {
            SampleContinentalDivideEnvelope(x, z, out massifScale, out Fraction outerPeakWeight);
            if (outerPeakWeight > Fraction.Zero)
                outerProminence = outerPeakWeight * F120 * ModelMath.SmoothStep(F0_015, F0_08, distFromChannel) * canyonWall;
        }
        Fraction withValley = valleyBase + massif * MassifReliefMeters * ridgeDetail * massifScale + outerProminence;

        if (withValley > CirqueMinElevMeters && withValley < CirqueMaxElevMeters)
        {
            Fraction cirqueMask = ModelMath.SmoothStep(CirqueMinElevMeters, CirqueFullElevMeters, withValley)
                * (Fraction.One - ModelMath.SmoothStep(CirqueFadeStartElevMeters, CirqueMaxElevMeters, withValley));
            Fraction cirque = -CirqueDepthMeters * ModelMath.SmoothStep(F0_66, F0_90, Fbm2(wx * F0_0042 + F11_2, wz * F0_0042 - F6_7, _seedDetail + 211)) * cirqueMask;
            withValley = withValley + cirque;
        }

        // Short-circuit alpine & outcrop strata whenever their elevation/valley masks are identically zero.
        bool needAlpine = withValley > AlpineCragMinElevMeters;
        bool needLowOutcrop = withValley > LowOutcropMinElevMeters && withValley < LowOutcropMaxElevMeters && distFromChannel > F0_022;
        Fraction alpineCrags = Fraction.Zero;
        Fraction lowOutcrops = Fraction.Zero;
        if (needAlpine || needLowOutcrop)
        {
            Fraction strataWarp = (Fbm2(x * F0_0075, z * F0_0075, _seedRidge + 73) - F0_5) * StrataWarpAmpMeters;
            Fraction dipCoord = withValley + F0_13 * x - F0_10 * z + strataWarp;
            Fraction rib0 = RidgeOctave(x * F0_046 + F3_1, z * F0_046 - F5_7, _seedDetail + 173);

            if (needAlpine)
            {
                Fraction alpineValleyClear = ModelMath.SmoothStep(F0_015, F0_06, distFromChannel) * ModelMath.SmoothStep(F0_02, F0_14, vTrib);
                Fraction alpineMask = ModelMath.SmoothStep(AlpineCragMinElevMeters, AlpineCragFullElevMeters, withValley) * alpineValleyClear;
                Fraction majorStrata = SawtoothLedge(dipCoord / MajorStrataSpacingMeters, F0_15, F0_55) * MajorStrataAmpMeters;
                Fraction minorStrata = SawtoothLedge(dipCoord / MinorStrataSpacingMeters, F0_18, F0_54) * MinorStrataAmpMeters;
                Fraction rib1 = RidgeOctave(x * F0_110 - F2_4, z * F0_110 + F4_3, _seedDetail + 197);
                Fraction rockRibs = rib0.Pow(F1_7) * F3 + rib1 * rib1 * F1_2 - Fraction.One;
                Fraction joint = (Fbm2(x * F0_028 + F11_4, z * F0_028 - F8_2, _seedDetail + 223) - F0_5).Abs();
                Fraction cleft = (Fraction.One - ModelMath.SmoothStep(Fraction.Zero, F0_10, joint)) * -F2;
                alpineCrags = (majorStrata + minorStrata + rockRibs + cleft) * alpineMask;
            }

            if (needLowOutcrop)
            {
                Fraction lowOutcropElevMask = ModelMath.SmoothStep(LowOutcropMinElevMeters, LowOutcropFullElevMeters, withValley)
                    * (Fraction.One - ModelMath.SmoothStep(AlpineCragMinElevMeters, LowOutcropMaxElevMeters, withValley));
                Fraction valleyWallMask = ModelMath.SmoothStep(F0_022, F0_095, distFromChannel);
                Fraction outcropPatch = F0_45 + F0_55 * ModelMath.SmoothStep(F0_28, F0_68, Fbm2(x * F0_018 + F4_7, z * F0_018 - F9_1, _seedRidge + 193));
                Fraction shoulderWeight = lowOutcropElevMask * valleyWallMask * outcropPatch;
                Fraction lowLedge = SawtoothLedge(dipCoord / LowLedgeSpacingMeters, F0_34, F0_54) * LowLedgeAmpMeters;
                Fraction lowRib = (rib0.Pow(F1_9) - F0_22) * F0_55;
                lowOutcrops = (lowLedge + lowRib) * shoulderWeight;
            }
        }

        // High-alpine sawtooth spires and deep vertical couloirs (standing on peaks/ridges, scoured clear of valley floors).
        Fraction highCrags = Fraction.Zero;
        if (withValley > HighAlpineCragMinElevMeters)
        {
            Fraction highValleyClear = ModelMath.SmoothStep(F0_015, F0_08, distFromChannel) * ModelMath.SmoothStep(F0_02, F0_14, vTrib);
            Fraction highAlpineMask = ModelMath.SmoothStep(HighAlpineCragMinElevMeters, HighAlpineCragFullElevMeters, withValley) * highValleyClear;
            Fraction spire0 = RidgeOctave(wx * F0_0085 + F4_2, wz * F0_0085 - F7_1, _seedRidge + 109).Pow(F1_8) * SpirePrimaryAmpMeters;
            Fraction spire1Raw = RidgeOctave(wx * F0_0185 - F6_3, wz * F0_0185 + F2_8, _seedRidge + 137);
            Fraction spire1 = spire1Raw * spire1Raw * SpireSecondaryAmpMeters;
            Fraction couloir = (Fraction.One - ModelMath.SmoothStep(Fraction.Zero, F0_22, (Fbm2(wx * F0_012 - F3_3, wz * F0_012 + F5_9, _seedValley + 89) - F0_5).Abs())) * -CouloirDepthMeters;
            highCrags = (spire0 + spire1 + couloir - HighCragOffsetMeters) * highAlpineMask;
        }

        // Sub-30 m micro-relief: woodland hills & hollows, hummocks, tussocks, and fine bumpiness.
        Fraction microMask = F0_14 + F0_86 * ModelMath.SmoothStep(F0_015, F0_14, distFromChannel);
        Fraction knolls = (Fbm2(x * F0_052, z * F0_052, _seedDetail + 67) - F0_5) * F2_4 * microMask;
        Fraction hummocks = (ValueNoise(x * F0_125, z * F0_125, _seedDetail + 79) - F0_5) * F1_1 * microMask;
        Fraction tussocks = (ValueNoise(x * F0_31, z * F0_31, _seedDetail + 113) - F0_5) * F0_52 * microMask;
        Fraction ripples = (ValueNoise(x * F0_60, z * F0_60, _seedDetail + 149) - F0_5) * F0_18;

        return (withValley + alpineCrags + lowOutcrops + highCrags + knolls + hummocks + tussocks + ripples)
            .LimitTo(Fraction.One, FMaxElev);
    }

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
        Fraction distFromChannel,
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

        // Exposed bedrock on towering fractured alpine cliff faces, high ridges, and steep low/mid escarpments.
        EvaluateAlpineRockThresholds(
            h,
            out Fraction rockSlopeThresholdPct,
            out Fraction rockLocalThresholdPct,
            out Fraction gravelSlopeThresholdPct,
            out bool atBedrockElev,
            out bool atHighRockStepElev,
            out bool atTalusElev,
            out bool belowLowScreeCutoff);

        if (atBedrockElev
            || slopePct >= rockSlopeThresholdPct
            || (atHighRockStepElev && localSlopePct >= F25)
            || (slopePct >= (IsTrueScaleRockies ? F52 : F36) && localSlopePct >= rockLocalThresholdPct))
            return "rock";

        // Talus / scree transition band below rocky slopes and subalpine aprons so rock never snaps straight to dirt.
        if (atTalusElev
            || slopePct >= gravelSlopeThresholdPct
            || (!IsTrueScaleRockies && belowLowScreeCutoff && slopePct >= F25 && localSlopePct >= F32))
            return "gravel";

        // Valley drainage floor (legacy water-table band only; true-scale Rockies wetness is purely hydrological).
        if (!IsTrueScaleRockies)
        {
            if (h <= _waterLevelM + MudMaxAboveWaterMeters && distFromChannel < F0_028)
                return "mud";
            if (h < _waterLevelM + SandMaxAboveWaterMeters && distFromChannel < F0_008 && slopePct < F15)
                return "sand";
        }

        // Damp conifer forest floor vs woodland meadows/openings.
        Fraction moisture = Fbm2(x * F0_016, z * F0_016, _seedMoisture);
        if (slopePct >= F14 || moisture < F0_44)
            return "dirt";

        return "grass";
    }

    private bool IsElevationInTrailBand(Fraction h)
    {
        if (IsTrueScaleRockies)
            return Geology.SampleEffectiveAslMeters(Meter.Meters(h)) < TrueRockiesTrailMaxAslMeters;
        return h > _waterLevelM + TrailMinAboveWaterMeters && h < TrailMaxElevMeters;
    }

    private bool IsWetBankGravelElev(Fraction h)
        => IsTrueScaleRockies
            ? Geology.SampleEffectiveAslMeters(Meter.Meters(h)) >= TrueRockiesWetGravelMinAslMeters
            : h >= F32;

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
        if (IsTrueScaleRockies)
        {
            Meter effAsl = Geology.SampleEffectiveAslMeters(Meter.Meters(h));
            Meter snowLineAsl = TrueRockiesSnowLineBaseAslMeters
                - TrueRockiesSnowLineNorthDropAslMeters * northFacing
                + Meter.Meters(noise01 * TrueRockiesSnowLineNoiseAmpMeters);
            return effAsl >= snowLineAsl;
        }
        Fraction snowLine = SnowLineBaseElevMeters - SnowLineNorthDropMeters * northFacing + noise01 * SnowLineNoiseAmpMeters;
        return h >= snowLine;
    }

    private void EvaluateAlpineRockThresholds(
        Fraction h,
        out Fraction rockSlopeThresholdPct,
        out Fraction rockLocalThresholdPct,
        out Fraction gravelSlopeThresholdPct,
        out bool atBedrockElev,
        out bool atHighRockStepElev,
        out bool atTalusElev,
        out bool belowLowScreeCutoff)
    {
        if (IsTrueScaleRockies)
        {
            Meter effAsl = Geology.SampleEffectiveAslMeters(Meter.Meters(h));
            Fraction alpineBlend = ModelMath.SmoothStep(TrueRockiesAlpineBlendLowAslMeters, TrueRockiesAlpineBlendHighAslMeters, effAsl);
            rockSlopeThresholdPct = ModelMath.Lerp(F68, F38, alpineBlend);
            rockLocalThresholdPct = ModelMath.Lerp(
                F72, F28,
                ModelMath.SmoothStep(TrueRockiesAlpineFineLowAslMeters, TrueRockiesAlpineBlendHighAslMeters, effAsl));
            gravelSlopeThresholdPct = ModelMath.Lerp(F52, F30, alpineBlend);
            atBedrockElev = effAsl >= TrueRockiesBedrockMinAslMeters;
            atHighRockStepElev = effAsl >= TrueRockiesHighRockStepAslMeters;
            atTalusElev = effAsl >= TrueRockiesTalusMinAslMeters;
            belowLowScreeCutoff = effAsl < TrueRockiesLowScreeMaxAslMeters;
            return;
        }

        Fraction legacyBlend = ModelMath.SmoothStep(CirqueMinElevMeters, F95, h);
        rockSlopeThresholdPct = ModelMath.Lerp(F46, F34, legacyBlend);
        rockLocalThresholdPct = ModelMath.Lerp(F50, F25, ModelMath.SmoothStep(F70, F95, h));
        gravelSlopeThresholdPct = ModelMath.Lerp(F29, F23, legacyBlend);
        atBedrockElev = h >= BedrockMinElevMeters;
        atHighRockStepElev = h >= F90;
        atTalusElev = h >= TalusMinElevMeters;
        belowLowScreeCutoff = h < F75;
    }

    private void SampleContinentalDivideEnvelope(
        Fraction x,
        Fraction z,
        out Fraction massifScale,
        out Fraction outerPeakWeight)
    {
        Fraction spineCenterX = (Fbm2(z * F0_00018 + F7_1, F3_4, _seedWarpX + 51) - F0_5) * F1800;
        Fraction distFromSpine = (x - spineCenterX).Abs();
        Fraction spineT = (distFromSpine / F9000).Limit01();
        Fraction spineWeight = Fraction.One - ModelMath.SmoothStep(Fraction.Zero, Fraction.One, spineT);
        Fraction baseScale = F0_22 + F0_90 * spineWeight;

        outerPeakWeight = Fraction.Zero;
        if (spineWeight < F0_84)
        {
            Fraction gx = x / F3600;
            Fraction gz = z / F3600;
            int ix = gx.FloorToInt();
            int iz = gz.FloorToInt();
            for (int dz = -1; dz <= 1; dz++)
            {
                long cz = (long)iz + dz;
                for (int dx = -1; dx <= 1; dx++)
                {
                    long cx = (long)ix + dx;
                    if (Hash01Raw(cx, cz, _seedRidge + 313) >= 0.24)
                        continue;

                    Fraction px = (Fraction.Of(cx) + F0_25 + F0_5 * Fraction.Of(Hash01Raw(cx, cz, _seedRidge + 317))) * F3600;
                    if (px.Abs() < F5500)
                        continue;

                    Fraction pz = (Fraction.Of(cz) + F0_25 + F0_5 * Fraction.Of(Hash01Raw(cx, cz, _seedRidge + 331))) * F3600;
                    Fraction radius = F1100 + F500 * Fraction.Of(Hash01Raw(cx, cz, _seedRidge + 347));
                    Fraction ddx = x - px;
                    Fraction ddz = z - pz;
                    Fraction distSq = ddx * ddx + ddz * ddz;
                    if (distSq >= radius * radius)
                        continue;

                    Fraction amp = F0_78 + F0_28 * Fraction.Of(Hash01Raw(cx, cz, _seedRidge + 359));
                    Fraction w = (Fraction.One - ModelMath.SmoothStep(Fraction.Zero, radius, distSq.Sqrt())) * amp;
                    if (w > outerPeakWeight)
                        outerPeakWeight = w;
                }
            }
        }

        massifScale = baseScale.Max(F0_22 + F0_90 * outerPeakWeight);
    }

    private static Fraction SawtoothLedge(Fraction u, Fraction edge0, Fraction edge1)
    {
        Fraction p = u - u.Floor();
        return ModelMath.SmoothStep(edge0, edge1, p) - p;
    }

    private static Fraction RidgeOctave(Fraction x, Fraction z, int seed)
    {
        Fraction n = ValueNoise(x, z, seed) * F2 - Fraction.One;
        Fraction absSmooth = (n * n + FCrestSmooth).Sqrt() - FCrestSmoothSqrt;
        Fraction r = (Fraction.One - absSmooth * FCrestInvDenom).Limit01();
        return r * r;
    }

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

        double v00 = Hash01Raw(x0, z0, seed);
        double v10 = Hash01Raw(x0 + 1, z0, seed);
        double v01 = Hash01Raw(x0, z0 + 1, seed);
        double v11 = Hash01Raw(x0 + 1, z0 + 1, seed);

        Fraction a = Fraction.Of(v00) + Fraction.Of(v10 - v00) * u;
        Fraction b = Fraction.Of(v01) + Fraction.Of(v11 - v01) * u;
        return a + (b - a) * v;
    }

    private static Fraction Fade(Fraction t) => t * t * t * (t * (t * F6 - F15) + F10);

    private static double Hash01Raw(long x, long z, int seed)
    {
        unchecked
        {
            ulong h = (ulong)x * 0x9E3779B97F4A7C15UL
                ^ (ulong)z * 0xBF58476D1CE4E5B9UL
                ^ (ulong)(uint)seed * 0x94D049BB133111EBUL;
            return (ModelMath.SplitMix64(h) >> 11) * HashScaleDouble;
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
