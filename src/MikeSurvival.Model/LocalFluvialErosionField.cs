using System;
using System.Collections.Concurrent;
using System.Collections.Generic;
using System.Diagnostics;
using System.Threading;
using System.Threading.Tasks;

namespace MikeSurvival.Model;

/// <summary>Equilibrated two-layer regolith/bedrock and open-channel fluvial sample at a world (X, Z) coordinate.</summary>
public readonly struct LocalFluvialSample
{
    public Meter SurfaceElevMeters { get; }
    public Meter RegolithThicknessMeters { get; }
    public Meter BedrockElevMeters { get; }
    public DischargeM3PerSec DischargeM3PerSec { get; }
    public Meter WaterSurfaceMeters { get; }
    public Meter WaterDepthMeters { get; }
    public Meter ChannelHalfWidthMeters { get; }
    public Fraction FlowDirX { get; }
    public Fraction FlowDirZ { get; }
    public Fraction WetnessFrac { get; }
    public Meter BedCarveMeters { get; }
    public Meter DistToWaterMeters { get; }
    public SpeedMps CurrentSpeedMps { get; }
    public ChannelSlope SlopeFrac { get; }
    public FroudeNumber FroudeNumber { get; }
    public Meter BaseGrainD50Meters { get; }
    public Fraction BedrockErodibilityFrac { get; }
    public Fraction FractureWeaknessFrac { get; }
    internal bool IsStandingPond { get; }

    public bool IsSubmerged => WaterDepthMeters > Meter.Zero && DischargeM3PerSec > DischargeM3PerSec.Zero;

    public LocalFluvialSample(
        Meter surfaceElevMeters,
        Meter regolithThicknessMeters,
        Meter bedrockElevMeters,
        DischargeM3PerSec dischargeM3PerSec,
        Meter waterSurfaceMeters,
        Meter waterDepthMeters,
        Meter channelHalfWidthMeters,
        Fraction flowDirX,
        Fraction flowDirZ,
        Fraction wetnessFrac,
        Meter bedCarveMeters,
        Meter distToWaterMeters,
        SpeedMps currentSpeedMps,
        ChannelSlope slopeFrac,
        FroudeNumber froudeNumber,
        Meter baseGrainD50Meters,
        Fraction bedrockErodibilityFrac,
        Fraction fractureWeaknessFrac)
        : this(
            surfaceElevMeters, regolithThicknessMeters, bedrockElevMeters,
            dischargeM3PerSec, waterSurfaceMeters, waterDepthMeters, channelHalfWidthMeters,
            flowDirX, flowDirZ, wetnessFrac, bedCarveMeters, distToWaterMeters,
            currentSpeedMps, slopeFrac, froudeNumber, baseGrainD50Meters,
            bedrockErodibilityFrac, fractureWeaknessFrac, isStandingPond: false)
    {
    }

    internal LocalFluvialSample(
        Meter surfaceElevMeters,
        Meter regolithThicknessMeters,
        Meter bedrockElevMeters,
        DischargeM3PerSec dischargeM3PerSec,
        Meter waterSurfaceMeters,
        Meter waterDepthMeters,
        Meter channelHalfWidthMeters,
        Fraction flowDirX,
        Fraction flowDirZ,
        Fraction wetnessFrac,
        Meter bedCarveMeters,
        Meter distToWaterMeters,
        SpeedMps currentSpeedMps,
        ChannelSlope slopeFrac,
        FroudeNumber froudeNumber,
        Meter baseGrainD50Meters,
        Fraction bedrockErodibilityFrac,
        Fraction fractureWeaknessFrac,
        bool isStandingPond)
    {
        SurfaceElevMeters = surfaceElevMeters;
        RegolithThicknessMeters = regolithThicknessMeters;
        BedrockElevMeters = bedrockElevMeters;
        DischargeM3PerSec = dischargeM3PerSec;
        WaterSurfaceMeters = waterSurfaceMeters;
        WaterDepthMeters = waterDepthMeters;
        ChannelHalfWidthMeters = channelHalfWidthMeters;
        FlowDirX = flowDirX;
        FlowDirZ = flowDirZ;
        WetnessFrac = wetnessFrac;
        BedCarveMeters = bedCarveMeters;
        DistToWaterMeters = distToWaterMeters;
        CurrentSpeedMps = currentSpeedMps;
        SlopeFrac = slopeFrac;
        FroudeNumber = froudeNumber;
        BaseGrainD50Meters = baseGrainD50Meters;
        BedrockErodibilityFrac = bedrockErodibilityFrac;
        FractureWeaknessFrac = fractureWeaknessFrac;
        IsStandingPond = isStandingPond;
    }
}

/// <summary>
/// 3-tier multi-millennial two-layer (regolith + bedrock) fluvial erosion-to-equilibrium solver:
/// - Tier 1 (62.5 m): <see cref="MacroWatershedGrid"/> regional drainage and valley Fastscape offset.
/// - Tier 2 (16 m): Macro-aligned Mesoscale Priority-Flood + D8 drainage tile (3,072 m core + 512 m apron)
///   with a lightweight 12-step Fastscape valley-guide pass along channel corridors.
/// - Tier 3 (2 m) 2-Stage Lazy DAG over 64 m cores (+ 48 m apron):
///   Stage 1 (<see cref="LocalErosionTile"/>): 30-step SPACE regolith/bedrock erosion + incision-localized
///   Roering hillslope diffusion on 64 m cores (+ 24 m apron) -> C1 seam-blended eroded terrain surface.
///   Stage 2 (<see cref="MacroFlowTile"/>): deterministic D8 thalweg trace + open-channel hydraulics along
///   active channel corridors of the 3,072 m macro tile, extracting seamless cross-tile stream polylines.
/// </summary>
public sealed class LocalFluvialErosionField
{
    public static readonly Meter LocalTileCoreSpanMeters = Meter.Create(64.0);
    public static readonly Meter LocalTileApronSpanMeters = Meter.Create(24.0);
    public static readonly Meter LocalCellSizeMeters = Meter.Create(2.0);
    public static readonly Meter MesoCellSizeMeters = Meter.Create(16.0);
    public static readonly Meter SeamBlendHalfWidthMeters = Meter.Create(8.0);

    private static readonly Meter MacroTileSpanMeters = Meter.Create(3072.0);
    private static readonly Meter MacroTileHalfSpanMeters = Meter.Create(1536.0);
    private static readonly Meter MesoCoreSpanMeters = MacroTileSpanMeters;
    private static readonly Meter MesoApronSpanMeters = Meter.Create(512.0);
    private static readonly Meter MesoSeamBlendHalfWidthMeters = Meter.Create(16.0);
    private const int MesoGridW = 256; // (3072 + 2*512) / 16

    private const int LocalCoreCells = 32;  // 64 / 2
    private const int LocalApronCells = 12; // 24 / 2
    private const int LocalGridW = LocalCoreCells + 2 * LocalApronCells; // 56
    private const int DryApronCells = 8;    // 16 / 2 (matches 16 m seamless hillside diffusion apron)
    private static readonly Meter DryTileApronSpanMeters = Meter.Create(16.0);
    private const int DryGridW = LocalCoreCells + 2 * DryApronCells; // 48
    private const int DryStoreStart = DryApronCells - StorePadCells; // 2
    private const int MacroFlowCoreCells = 1536; // 3072 / 2
    private const int MacroFlowApronCells = 24;  // 48 / 2
    private static readonly Meter MacroFlowApronSpanMeters = Meter.Create(48.0);
    private const int MacroFlowGridW = MacroFlowCoreCells + 2 * MacroFlowApronCells; // 1584
    private const int StorePadCells = 6;    // ±12 m around 64 m core covers ±8 m seam + quad neighbors
    private const int StoreStart = LocalApronCells - StorePadCells; // 6
    private const int StoreEnd = LocalApronCells + LocalCoreCells + StorePadCells; // 50
    private const int StoreSide = StoreEnd - StoreStart; // 44

    // Geomorphology and SPACE constants (Caine 1996; Wolman & Miller 1960; Stock & Montgomery 1999; Shobe et al. 2017; Yuan et al. 2019; Roering et al. 1999).
    private static readonly SpeedMps BaseRunoffRateMps = SpeedMps.Mps(Fraction.Of(450.0e-9));
    private static readonly SpeedMps AlpineRunoffRateMps = SpeedMps.Mps(Fraction.Of(1040.0e-9));
    private static readonly Fraction BankfullFlowScaleFrac = Fraction.Of(1.85);
    private static readonly SpeedMps RefRunoffScaleMps = BaseRunoffRateMps * BankfullFlowScaleFrac;
    private static readonly ManningRoughness ManningN = ManningRoughness.Of(Fraction.Of(0.045));
    private static readonly Fraction CriticalShieldsTauStarFrac = Fraction.Of(0.045);
    private static readonly Fraction SedimentSpecificGravityMinusOneFrac = Fraction.Of(1.65);
    private static readonly Fraction GravityMps2Frac = Fraction.Of(9.80665);
    private static readonly DensityKgPerM3 RhoWaterKgPerM3 = DensityKgPerM3.KgPerM3(Fraction.Of(1000.0));
    private static readonly Fraction SubmergedRhoGFrac = RhoWaterKgPerM3.KgPerM3() * SedimentSpecificGravityMinusOneFrac * GravityMps2Frac;
    private static readonly ErodibilityPerYear SoilErodibilityKPerYear = ErodibilityPerYear.PerYear(Fraction.Of(7.8e-4));
    private static readonly ErodibilityPerYear BedrockErodibilityKPerYear = ErodibilityPerYear.PerYear(Fraction.Of(3.8e-7));
    private static readonly ErodibilityPerYear MesoSoilGuideKPerYear = ErodibilityPerYear.PerYear(Fraction.Of(1.6e-5));
    private static readonly ErodibilityPerYear MesoGuideKPerYear = ErodibilityPerYear.PerYear(Fraction.Of(1.1e-7));
    private static readonly WorldYears MesoGuideTotalYears = WorldYears.Years(Fraction.Of(10000.0));
    private const int MesoGuideSteps = 12;
    private static readonly Meter AlluvialShieldScaleHStarMeters = Meter.Create(0.20);
    private static readonly Fraction SedimentDepositionRatioGFrac = Fraction.Of(0.21);
    private static readonly Fraction BedrockRetainedFrac = Fraction.Of(1.0 - 0.45);
    private static readonly Meter SoilProdP0PerYearMeters = Meter.Create(6.5e-5);
    private static readonly Meter SoilProdDepthScaleHStarMeters = Meter.Create(0.50);
    private static readonly Meter MaxWeatheringBedCutPerStepMeters = Meter.Create(0.12);
    private static readonly Meter FrostCrackLowAslMeters = Meter.Create(2800.0);
    private static readonly Meter FrostCrackPeakAslMeters = Meter.Create(3350.0);
    private static readonly Meter FrostCrackHighAslMeters = Meter.Create(3900.0);
    private static readonly Fraction FrostCrackPeakBoostFrac = Fraction.Of(0.55);
    private static readonly Fraction FrostCrackNorthBiasFrac = Fraction.Of(0.35);
    private static readonly Fraction FrostCrackHighTaperFrac = Fraction.Of(0.25);
    private static readonly Fraction MinLithWeathFactorFrac = Fraction.Of(0.12);
    private static readonly Fraction MaxLithWeathFactorFrac = Fraction.Of(3.50);
    private static readonly Fraction FractureWeathBoostFrac = Fraction.Of(1.20);
    private static readonly Fraction RockToSoilDensityRatioFrac = Fraction.Of(1.35);
    private static readonly Fraction GraniticBaseCdfFrac = Fraction.Of(0.24);
    private static readonly Fraction GraniticFractureCdfBoostFrac = Fraction.Of(0.14);
    private static readonly Fraction RibBedrockLiftFrac = Fraction.Of(0.70);
    private static readonly Fraction RibSoilDisplaceFrac = Fraction.Of(0.70);
    private static readonly Meter MinRibRegolithMeters = Meter.Create(0.06);
    private static readonly Fraction FaultBedrockDipFrac = Fraction.Of(0.80);
    private static readonly Fraction LithReliefSlopeLowFrac = Fraction.Of(0.04);
    private static readonly Fraction LithReliefSlopeHighFrac = Fraction.Of(0.12);
    private static readonly Meter ChannelCorridorClearInnerMeters = Meter.Create(28.0);
    private static readonly Meter ChannelCorridorClearOuterMeters = Meter.Create(44.0);
    private static readonly DiffusivityM2PerYear BaseHillslopeDiffusivityM2PerYr = DiffusivityM2PerYear.M2PerYear(Fraction.Of(0.0022));
    private static readonly DiffusivityM2PerYear NorthAspectDiffusivityGainM2PerYr = DiffusivityM2PerYear.M2PerYear(Fraction.Of(0.0023));
    private static readonly DiffusivityM2PerYear SolifluctionDiffusivityGainM2PerYr = DiffusivityM2PerYear.M2PerYear(Fraction.Of(0.0050));
    private static readonly Meter SolifluctionLowAslMeters = Meter.Create(2850.0);
    private static readonly Meter SolifluctionHighAslMeters = Meter.Create(3650.0);
    private static readonly DiffusivityM2PerYear HillslopeDiffusivityM2PerYr = DiffusivityM2PerYear.M2PerYear(Fraction.Of(0.015));
    private static readonly Fraction CriticalSlopeScSqFrac = Fraction.Of(Math.Tan(35.0 * Math.PI / 180.0) * Math.Tan(35.0 * Math.PI / 180.0));
    private static readonly Fraction ReposeSlopeTanFrac = Fraction.Of(Math.Tan(32.0 * Math.PI / 180.0));
    private static readonly Fraction HillsideCriticalSlopeScSqFrac = Fraction.Of(Math.Tan(38.0 * Math.PI / 180.0) * Math.Tan(38.0 * Math.PI / 180.0));
    private static readonly Fraction HillsideReposeSlopeTanFrac = Fraction.Of(Math.Tan(33.0 * Math.PI / 180.0));
    private static readonly WorldYears TotalYears = WorldYears.Years(Fraction.Of(10000.0));
    private const int ErosionSteps = 30;
    private const int DryHillsideWeatheringSteps = 10;
    private const int HillSubstepsPerSpaceStep = 1;
    private const int DryHillSubstepsPerWeatheringStep = 3;
    private const int LegacyHillSubstepsPerSpaceStep = 2;
    private static readonly Fraction BankfullFreeboardScaleFrac = Fraction.Of(1.48); // Holocene bankfull cutbank freeboard [D]
    private static readonly Fraction TwoThirdsFrac = Fraction.Of(2.0 / 3.0);
    private static readonly Fraction MinFlowScaleFrac = Fraction.Of(0.20);
    private static readonly Fraction MaxFlowScaleFrac = Fraction.Of(2.50);
    private static readonly Fraction FlowScaleUnityEpsFrac = Fraction.Of(1e-4);
    private static readonly Meter PriorityFloodEpsMeters = Meter.Create(1e-4);

    private static readonly DischargeM3PerSec MinRillBaseQM3PerSec = DischargeM3PerSec.M3PerSec(Fraction.Of(0.022));
    private static readonly DischargeM3PerSec PerennialBaseQM3PerSec = DischargeM3PerSec.M3PerSec(Fraction.Of(0.022));
    private static readonly DischargeM3PerSec CreekBaseQM3PerSec = DischargeM3PerSec.M3PerSec(Fraction.Of(0.10));
    private static readonly DischargeM3PerSec RiverBaseQM3PerSec = DischargeM3PerSec.M3PerSec(Fraction.Of(0.65));
    private static readonly AreaM2 ChannelInitAreaSlope2M2 = AreaM2.SquareMeters(Fraction.Of(1000.0));

    private static readonly Meter MinElevMeters = Meter.Create(0.5);
    private static readonly Meter MinBedrockElevMeters = Meter.Create(0.2);
    private static readonly Meter MinD50Meters = Meter.Create(0.001);
    private static readonly Meter MinSegmentLengthMeters = Meter.Create(0.05);
    private static readonly Meter MinChannelWidthMeters = Meter.Create(0.35);
    private static readonly Meter MinMeanDepthMeters = Meter.Create(0.02);
    private static readonly ChannelSlope MinHydSlope = ChannelSlope.Ratio(Fraction.Of(0.0015));
    private static readonly Fraction MaxDryBankWetnessFrac = Fraction.Of(0.48);

    private static readonly Fraction F0_5 = Fraction.Of(0.5);
    private static readonly Fraction F0_25 = Fraction.Of(0.25);
    private static readonly Fraction F0_6 = Fraction.Of(0.6);
    private static readonly Fraction F0_85 = Fraction.Of(0.85);
    private static readonly Fraction F1_5 = Fraction.Of(1.5);
    private static readonly Fraction F1e_6 = Fraction.Of(1e-6);
    private static readonly Fraction F1e_12 = Fraction.Of(1e-12);
    private static readonly Fraction FSqrt2 = Fraction.Of(1.4142135623730951);
    private static readonly Meter AlpineElevLowMeters = Meter.Create(85.0);
    private static readonly Meter AlpineElevHighMeters = Meter.Create(215.0);
    private static readonly Meter TrueRockiesAlpineElevLowAslMeters = Meter.Create(3120.0);
    private static readonly Meter TrueRockiesAlpineElevHighAslMeters = Meter.Create(3600.0);
    private static readonly Meter M0_0021 = Meter.Create(0.0021);
    private static readonly Meter M0_01 = Meter.Create(0.01);
    private static readonly Meter M0_02 = Meter.Create(0.02);
    private static readonly Meter M0_05 = Meter.Create(0.05);
    private static readonly Meter M0_15 = Meter.Create(0.15);
    private static readonly Meter M0_25 = Meter.Create(0.25);
    private static readonly Meter M0_30 = Meter.Create(0.30);
    private static readonly Meter M0_35 = Meter.Create(0.35);
    private static readonly Meter M0_50 = Meter.Create(0.50);
    private static readonly Meter M0_55 = Meter.Create(0.55);
    private static readonly Meter M0_75 = Meter.Create(0.75);
    private static readonly Meter M0_85 = Meter.Create(0.85);
    private static readonly Meter M1_5 = Meter.Create(1.5);
    private static readonly Meter M2_2 = Meter.Create(2.2);
    private static readonly Meter M2_5 = Meter.Create(2.5);
    private static readonly Meter M3_5 = Meter.Create(3.5);
    private static readonly Meter M4_0 = Meter.Create(4.0);
    private static readonly Meter M6_0 = Meter.Create(6.0);
    private static readonly Meter M8_0 = Meter.Create(8.0);
    private static readonly Meter M9_5 = Meter.Create(9.5);
    private static readonly Meter M10_0 = Meter.Create(10.0);
    private static readonly Meter M16_0 = Meter.Create(16.0);
    private static readonly Meter M24_0 = Meter.Create(24.0);
    private static readonly Meter M32_0 = Meter.Create(32.0);
    private static readonly Meter M64_0 = Meter.Create(64.0);
    private static readonly Meter M100_0 = Meter.Create(100.0);
    private static readonly Meter M500_0 = Meter.Create(500.0);
    private static readonly Meter M1000_0 = Meter.Create(1000.0);
    private static readonly Fraction HeyThorneWidthCoeff = Fraction.Of(2.73);
    private static readonly Fraction MacroBasinDrainScaleFrac = Fraction.Of(450.0 / 85.0);
    private static readonly Fraction[] MfdChannelDistWeights =
    {
        Fraction.One, FSqrt2, Fraction.One, FSqrt2, Fraction.One, FSqrt2, Fraction.One, FSqrt2
    };
    private static readonly Fraction FInvSqrt2 = Fraction.Of(0.7071067811865475);
    private static readonly Fraction[] MfdDirFactors =
    {
        Fraction.One, FInvSqrt2, Fraction.One, FInvSqrt2, Fraction.One, FInvSqrt2, Fraction.One, FInvSqrt2
    };
    private static readonly DischargeM3PerSec MfdChannelQGate = DischargeM3PerSec.M3PerSec(Fraction.Of(0.015));

    private const int MaxCachedMesoTiles = 24;
    private const int MaxCachedLocalTiles = 8192;
    private const int MaxCachedMacroFlowTiles = 16;

    private static readonly int[] Dx8 = { 1, 1, 0, -1, -1, -1, 0, 1 };
    private static readonly int[] Dz8 = { 0, 1, 1, 1, 0, -1, -1, -1 };

    private readonly TerrainField _terrain;
    private readonly ConcurrentDictionary<(int Mx, int Mz), Lazy<MesoDrainageTile>> _mesoTiles = new();
    private readonly ConcurrentDictionary<(int Tx, int Tz), Lazy<LocalErosionTile>> _erosionTiles = new();
    private readonly ConcurrentDictionary<(int Mx, int Mz), Lazy<MacroFlowTile>> _macroFlowTiles = new();
    private readonly object _mesoTrimLock = new();
    private readonly object _erosionTrimLock = new();
    private readonly object _flowTrimLock = new();

    internal LocalFluvialErosionField(TerrainField terrain)
    {
        _terrain = terrain ?? throw new ArgumentNullException(nameof(terrain));
    }

    public int CachedMesoTileCount => _mesoTiles.Count;
    public int CachedLocalTileCount => _erosionTiles.Count;

    public LocalFluvialSample SampleAt(Meter xMeters, Meter zMeters)
        => SampleAtCore(xMeters, zMeters, includeGeology: true, watershedFlowScaleFrac: Fraction.One);

    internal LocalFluvialSample SampleAtFastHydrology(Meter xMeters, Meter zMeters)
        => SampleAtCore(xMeters, zMeters, includeGeology: false, watershedFlowScaleFrac: Fraction.One);

    internal LocalFluvialSample SampleAtFastHydrology(Meter xMeters, Meter zMeters, Fraction watershedFlowScaleFrac)
        => SampleAtCore(xMeters, zMeters, includeGeology: false, watershedFlowScaleFrac: watershedFlowScaleFrac);

    private bool HasChannelNearPoint(Meter xMeters, Meter zMeters, Meter radiusMeters)
    {
        int mx = WorldToMesoTileCoord(xMeters);
        int mz = WorldToMesoTileCoord(zMeters);
        MesoDrainageTile m00 = GetOrBuildMesoTile(mx, mz);
        if (m00.HasActivityInBounds(
            xMeters - radiusMeters, zMeters - radiusMeters,
            xMeters + radiusMeters, zMeters + radiusMeters,
            DischargeM3PerSec.Zero, channelsOnly: true))
            return true;

        ComputeAxisSeamBlend(mx, MesoCoreMinMeters(mx), MesoCoreSpanMeters, SeamBlendHalfWidthMeters, xMeters, out int nmx, out Fraction wx);
        ComputeAxisSeamBlend(mz, MesoCoreMinMeters(mz), MesoCoreSpanMeters, SeamBlendHalfWidthMeters, zMeters, out int nmz, out Fraction wz);
        if (wx > Fraction.Zero && GetOrBuildMesoTile(nmx, mz).HasActivityInBounds(
            xMeters - radiusMeters, zMeters - radiusMeters,
            xMeters + radiusMeters, zMeters + radiusMeters,
            DischargeM3PerSec.Zero, channelsOnly: true))
            return true;
        if (wz > Fraction.Zero && GetOrBuildMesoTile(mx, nmz).HasActivityInBounds(
            xMeters - radiusMeters, zMeters - radiusMeters,
            xMeters + radiusMeters, zMeters + radiusMeters,
            DischargeM3PerSec.Zero, channelsOnly: true))
            return true;
        if (wx > Fraction.Zero && wz > Fraction.Zero && GetOrBuildMesoTile(nmx, nmz).HasActivityInBounds(
            xMeters - radiusMeters, zMeters - radiusMeters,
            xMeters + radiusMeters, zMeters + radiusMeters,
            DischargeM3PerSec.Zero, channelsOnly: true))
            return true;
        return false;
    }

    private bool HasChannelNear32m(Meter xMeters, Meter zMeters)
    {
        int mx = WorldToMesoTileCoord(xMeters);
        int mz = WorldToMesoTileCoord(zMeters);
        MesoDrainageTile m00 = GetOrBuildMesoTile(mx, mz);
        if (m00.HasChannelNear32m(xMeters, zMeters))
            return true;

        ComputeAxisSeamBlend(mx, MesoCoreMinMeters(mx), MesoCoreSpanMeters, SeamBlendHalfWidthMeters, xMeters, out int nmx, out Fraction wx);
        ComputeAxisSeamBlend(mz, MesoCoreMinMeters(mz), MesoCoreSpanMeters, SeamBlendHalfWidthMeters, zMeters, out int nmz, out Fraction wz);
        if (wx > Fraction.Zero && GetOrBuildMesoTile(nmx, mz).HasChannelNear32m(xMeters, zMeters))
            return true;
        if (wz > Fraction.Zero && GetOrBuildMesoTile(mx, nmz).HasChannelNear32m(xMeters, zMeters))
            return true;
        if (wx > Fraction.Zero && wz > Fraction.Zero && GetOrBuildMesoTile(nmx, nmz).HasChannelNear32m(xMeters, zMeters))
            return true;
        return false;
    }

    private LocalFluvialSample SampleAtCore(Meter xMeters, Meter zMeters, bool includeGeology, Fraction watershedFlowScaleFrac)
    {
        LocalFluvialSample flow;
        if (!HasChannelNear32m(xMeters, zMeters))
        {
            Meter surf = SampleStage1ErodedMeters(xMeters, zMeters);
            flow = new LocalFluvialSample(
                surf, Meter.Zero, Meter.Max(MinBedrockElevMeters, surf),
                DischargeM3PerSec.Zero, surf, Meter.Zero, Meter.Zero,
                Fraction.Zero, Fraction.Zero, Fraction.Zero, Meter.Zero, M100_0,
                SpeedMps.Zero, ChannelSlope.Zero, FroudeNumber.Zero,
                MinD50Meters, Fraction.One, Fraction.Zero);
        }
        else
        {
            int mx = WorldToMesoTileCoord(xMeters);
            int mz = WorldToMesoTileCoord(zMeters);
            ComputeAxisSeamBlend(mx, MesoCoreMinMeters(mx), MesoCoreSpanMeters, SeamBlendHalfWidthMeters, xMeters, out int nmx, out Fraction wx);
            ComputeAxisSeamBlend(mz, MesoCoreMinMeters(mz), MesoCoreSpanMeters, SeamBlendHalfWidthMeters, zMeters, out int nmz, out Fraction wz);
            if (wx <= Fraction.Zero && wz <= Fraction.Zero)
            {
                flow = GetOrBuildMacroFlowTile(mx, mz).Sample(this, xMeters, zMeters, watershedFlowScaleFrac);
            }
            else
            {
                ComputeSeamWeights(wx, wz, out Fraction w00, out Fraction w10, out Fraction w01, out Fraction w11);
                LocalFluvialSample s00 = GetOrBuildMacroFlowTile(mx, mz).Sample(this, xMeters, zMeters, watershedFlowScaleFrac);
                LocalFluvialSample s10 = w10 > Fraction.Zero ? GetOrBuildMacroFlowTile(nmx, mz).Sample(this, xMeters, zMeters, watershedFlowScaleFrac) : s00;
                LocalFluvialSample s01 = w01 > Fraction.Zero ? GetOrBuildMacroFlowTile(mx, nmz).Sample(this, xMeters, zMeters, watershedFlowScaleFrac) : s00;
                LocalFluvialSample s11 = w11 > Fraction.Zero ? GetOrBuildMacroFlowTile(nmx, nmz).Sample(this, xMeters, zMeters, watershedFlowScaleFrac) : s00;
                flow = BlendSamples(in s00, in s10, in s01, in s11, w00, w10, w01, w11);
            }
        }

        if (!includeGeology)
            return flow;

        SampleGeologyState(
            xMeters, zMeters,
            out Meter regolithThickness,
            out Meter bedrockElev,
            out Meter d50,
            out Fraction erodFactor,
            out Fraction fractureWeakness);

        return new LocalFluvialSample(
            flow.SurfaceElevMeters,
            regolithThickness,
            bedrockElev,
            flow.DischargeM3PerSec,
            flow.WaterSurfaceMeters,
            flow.WaterDepthMeters,
            flow.ChannelHalfWidthMeters,
            flow.FlowDirX,
            flow.FlowDirZ,
            flow.WetnessFrac,
            flow.BedCarveMeters,
            flow.DistToWaterMeters,
            flow.CurrentSpeedMps,
            flow.SlopeFrac,
            flow.FroudeNumber,
            d50,
            erodFactor,
            fractureWeakness,
            flow.IsStandingPond);
    }

    public Meter SampleErodedElevationMeters(Meter xMeters, Meter zMeters)
    {
        if (!HasChannelNear32m(xMeters, zMeters))
            return SampleStage1ErodedMeters(xMeters, zMeters);

        int mx = WorldToMesoTileCoord(xMeters);
        int mz = WorldToMesoTileCoord(zMeters);
        ComputeAxisSeamBlend(mx, MesoCoreMinMeters(mx), MesoCoreSpanMeters, SeamBlendHalfWidthMeters, xMeters, out int nmx, out Fraction wx);
        ComputeAxisSeamBlend(mz, MesoCoreMinMeters(mz), MesoCoreSpanMeters, SeamBlendHalfWidthMeters, zMeters, out int nmz, out Fraction wz);
        if (wx <= Fraction.Zero && wz <= Fraction.Zero)
            return GetOrBuildMacroFlowTile(mx, mz).SampleSurfaceOnly(this, xMeters, zMeters);

        ComputeSeamWeights(wx, wz, out Fraction w00, out Fraction w10, out Fraction w01, out Fraction w11);
        Meter z00 = GetOrBuildMacroFlowTile(mx, mz).SampleSurfaceOnly(this, xMeters, zMeters);
        Fraction zWeighted = z00.Meters() * w00;
        if (w10 > Fraction.Zero)
            zWeighted += GetOrBuildMacroFlowTile(nmx, mz).SampleSurfaceOnly(this, xMeters, zMeters).Meters() * w10;
        if (w01 > Fraction.Zero)
            zWeighted += GetOrBuildMacroFlowTile(mx, nmz).SampleSurfaceOnly(this, xMeters, zMeters).Meters() * w01;
        if (w11 > Fraction.Zero)
            zWeighted += GetOrBuildMacroFlowTile(nmx, nmz).SampleSurfaceOnly(this, xMeters, zMeters).Meters() * w11;

        return Meter.Max(MinElevMeters, Meter.Meters(zWeighted));
    }

    internal Meter SampleBedElevationForLakeRim(Meter xMeters, Meter zMeters)
        => SampleStage1ErodedMeters(xMeters, zMeters);

    internal Meter SampleUnblendedLocalTileSurfaceMeters(int tx, int tz, Meter xMeters, Meter zMeters)
        => GetOrBuildErosionTile(tx, tz).SampleSurfaceOnly(xMeters, zMeters);

    internal bool HasFluvialActivityInLocalTile(int tx, int tz)
    {
        Meter coreMinX = LocalTileCoreSpanMeters * Fraction.Of(tx);
        Meter coreMinZ = LocalTileCoreSpanMeters * Fraction.Of(tz);
        Meter coreMaxX = coreMinX + LocalTileCoreSpanMeters;
        Meter coreMaxZ = coreMinZ + LocalTileCoreSpanMeters;
        Meter centerX = coreMinX + LocalTileCoreSpanMeters * F0_5;
        Meter centerZ = coreMinZ + LocalTileCoreSpanMeters * F0_5;
        MesoDrainageTile meso = GetOrBuildMesoTile(WorldToMesoTileCoord(centerX), WorldToMesoTileCoord(centerZ));
        return meso.HasActivityInBounds(coreMinX - M24_0, coreMinZ - M24_0, coreMaxX + M24_0, coreMaxZ + M24_0, DischargeM3PerSec.Zero, channelsOnly: true);
    }

    internal Meter SampleStage1ErodedMeters(Meter xMeters, Meter zMeters)
    {
        int tx = WorldToLocalTileCoord(xMeters);
        int tz = WorldToLocalTileCoord(zMeters);
        ComputeSeamBlend(tx, tz, xMeters, zMeters, out int ntx, out Fraction wx, out int ntz, out Fraction wz);
        if (wx <= Fraction.Zero && wz <= Fraction.Zero)
            return GetOrBuildErosionTile(tx, tz).SampleSurfaceOnly(xMeters, zMeters);

        ComputeSeamWeights(wx, wz, out Fraction w00, out Fraction w10, out Fraction w01, out Fraction w11);
        Meter z00 = GetOrBuildErosionTile(tx, tz).SampleSurfaceOnly(xMeters, zMeters);
        Fraction zWeighted = z00.Meters() * w00;
        if (w10 > Fraction.Zero)
            zWeighted += GetOrBuildErosionTile(ntx, tz).SampleSurfaceOnly(xMeters, zMeters).Meters() * w10;
        if (w01 > Fraction.Zero)
            zWeighted += GetOrBuildErosionTile(tx, ntz).SampleSurfaceOnly(xMeters, zMeters).Meters() * w01;
        if (w11 > Fraction.Zero)
            zWeighted += GetOrBuildErosionTile(ntx, ntz).SampleSurfaceOnly(xMeters, zMeters).Meters() * w11;

        return Meter.Max(MinElevMeters, Meter.Meters(zWeighted));
    }

    internal void SampleGeologyState(
        Meter xMeters,
        Meter zMeters,
        out Meter regolithThicknessMeters,
        out Meter bedrockElevMeters,
        out Meter baseGrainD50Meters,
        out Fraction bedrockErodibilityFrac,
        out Fraction fractureWeaknessFrac)
    {
        int tx = WorldToLocalTileCoord(xMeters);
        int tz = WorldToLocalTileCoord(zMeters);
        ComputeSeamBlend(tx, tz, xMeters, zMeters, out int ntx, out Fraction wx, out int ntz, out Fraction wz);
        if (wx <= Fraction.Zero && wz <= Fraction.Zero)
        {
            GetOrBuildErosionTile(tx, tz).SampleGeology(
                xMeters, zMeters,
                out regolithThicknessMeters, out bedrockElevMeters, out baseGrainD50Meters,
                out bedrockErodibilityFrac, out fractureWeaknessFrac);
            return;
        }

        ComputeSeamWeights(wx, wz, out Fraction w00, out Fraction w10, out Fraction w01, out Fraction w11);
        GetOrBuildErosionTile(tx, tz).SampleGeology(
            xMeters, zMeters,
            out Meter reg00, out Meter bed00, out Meter d50_00, out Fraction er00, out Fraction fw00);
        Meter reg10 = reg00, bed10 = bed00, d50_10 = d50_00;
        Fraction er10 = er00, fw10 = fw00;
        if (w10 > Fraction.Zero)
            GetOrBuildErosionTile(ntx, tz).SampleGeology(xMeters, zMeters, out reg10, out bed10, out d50_10, out er10, out fw10);

        Meter reg01 = reg00, bed01 = bed00, d50_01 = d50_00;
        Fraction er01 = er00, fw01 = fw00;
        if (w01 > Fraction.Zero)
            GetOrBuildErosionTile(tx, ntz).SampleGeology(xMeters, zMeters, out reg01, out bed01, out d50_01, out er01, out fw01);

        Meter reg11 = reg00, bed11 = bed00, d50_11 = d50_00;
        Fraction er11 = er00, fw11 = fw00;
        if (w11 > Fraction.Zero)
            GetOrBuildErosionTile(ntx, ntz).SampleGeology(xMeters, zMeters, out reg11, out bed11, out d50_11, out er11, out fw11);

        regolithThicknessMeters = Meter.Max(Meter.Zero, BlendMeters(reg00, reg10, reg01, reg11, w00, w10, w01, w11));
        bedrockElevMeters = Meter.Max(MinBedrockElevMeters, BlendMeters(bed00, bed10, bed01, bed11, w00, w10, w01, w11));
        baseGrainD50Meters = Meter.Max(MinD50Meters, BlendMeters(d50_00, d50_10, d50_01, d50_11, w00, w10, w01, w11));
        bedrockErodibilityFrac = Fraction.Max(Fraction.Zero, BlendFractions(er00, er10, er01, er11, w00, w10, w01, w11));
        fractureWeaknessFrac = BlendFractions(fw00, fw10, fw01, fw11, w00, w10, w01, w11).Limit01();
    }

    internal WaterSample ToWaterSample(in LocalFluvialSample s, Meter bedElevMeters)
    {
        if (s.IsSubmerged)
        {
            WaterKind kind = s.IsStandingPond ? WaterKind.Tarn : ClassifyStreamKind(s.DischargeM3PerSec);
            Meter depth = Meter.Max(Meter.Zero, s.WaterSurfaceMeters - bedElevMeters);
            if (depth > Meter.Zero)
            {
                return new WaterSample(
                    kind,
                    s.WaterSurfaceMeters,
                    depth,
                    s.IsStandingPond
                        ? Meter.Create(4.0)
                        : Meter.Max(MinChannelWidthMeters, s.ChannelHalfWidthMeters * Fraction.Of(2.0)),
                    s.BedCarveMeters,
                    s.IsStandingPond ? SpeedMps.Zero : s.CurrentSpeedMps,
                    s.DischargeM3PerSec,
                    s.IsStandingPond ? Fraction.Zero : s.FlowDirX,
                    s.IsStandingPond ? Fraction.Zero : s.FlowDirZ,
                    Fraction.One,
                    s.IsStandingPond ? ChannelSlope.Zero : s.SlopeFrac,
                    s.IsStandingPond ? FroudeNumber.Zero : s.FroudeNumber);
            }
        }

        return new WaterSample(
            WaterKind.None,
            bedElevMeters,
            Meter.Zero,
            Meter.Zero,
            s.BedCarveMeters,
            SpeedMps.Zero,
            DischargeM3PerSec.Zero,
            Fraction.Zero,
            Fraction.Zero,
            s.WetnessFrac,
            ChannelSlope.Zero,
            FroudeNumber.Zero);
    }

    public void CollectStreamSegmentsInBounds(
        Meter minXMeters,
        Meter minZMeters,
        Meter maxXMeters,
        Meter maxZMeters,
        List<StreamReachSegment> destination)
    {
        if (destination == null) throw new ArgumentNullException(nameof(destination));

        Meter minX = Meter.Min(minXMeters, maxXMeters);
        Meter maxX = Meter.Max(minXMeters, maxXMeters);
        Meter minZ = Meter.Min(minZMeters, maxZMeters);
        Meter maxZ = Meter.Max(minZMeters, maxZMeters);

        int mx0 = WorldToMesoTileCoord(minX);
        int mx1 = WorldToMesoTileCoord(maxX);
        int mz0 = WorldToMesoTileCoord(minZ);
        int mz1 = WorldToMesoTileCoord(maxZ);
        int tx0 = WorldToLocalTileCoord(minX - M8_0);
        int tx1 = WorldToLocalTileCoord(maxX + M8_0);
        int tz0 = WorldToLocalTileCoord(minZ - M8_0);
        int tz1 = WorldToLocalTileCoord(maxZ + M8_0);

        bool multiMacro = mx0 != mx1 || mz0 != mz1;
        var rawCollected = new List<StreamReachSegment>(Math.Max(16, (tx1 - tx0 + 1) * (tz1 - tz0 + 1) * 12));

        for (int mz = mz0; mz <= mz1; mz++)
        {
            for (int mx = mx0; mx <= mx1; mx++)
            {
                MacroFlowTile mTile = GetOrBuildMacroFlowTile(mx, mz);
                if (mTile.IsDry) continue;
                int mTx0 = WorldToLocalTileCoord(MesoCoreMinMeters(mx));
                int mTx1 = WorldToLocalTileCoord(MesoCoreMinMeters(mx) + MacroTileSpanMeters - M0_25);
                int mTz0 = WorldToLocalTileCoord(MesoCoreMinMeters(mz));
                int mTz1 = WorldToLocalTileCoord(MesoCoreMinMeters(mz) + MacroTileSpanMeters - M0_25);
                int qTx0 = Math.Max(tx0, mTx0 - 1);
                int qTx1 = Math.Min(tx1, mTx1 + 1);
                int qTz0 = Math.Max(tz0, mTz0 - 1);
                int qTz1 = Math.Min(tz1, mTz1 + 1);
                for (int tz = qTz0; tz <= qTz1; tz++)
                {
                    for (int tx = qTx0; tx <= qTx1; tx++)
                    {
                        StreamReachSegment[] segs = mTile.GetBucketSegments(tx, tz);
                        for (int i = 0; i < segs.Length; i++)
                        {
                            StreamReachSegment seg = segs[i];
                            int emx = WorldToMesoTileCoord(seg.EndXMeters);
                            int emz = WorldToMesoTileCoord(seg.EndZMeters);
                            if (emx < mx0 || emx > mx1 || emz < mz0 || emz > mz1) continue;
                            Meter segPad = Meter.Max(seg.StartWidthMeters, seg.EndWidthMeters) * F0_5 + Meter.Create(1.0);
                            Meter sMinX = Meter.Min(seg.StartXMeters, seg.EndXMeters) - segPad;
                            Meter sMaxX = Meter.Max(seg.StartXMeters, seg.EndXMeters) + segPad;
                            if (sMaxX < minX || sMinX > maxX) continue;
                            Meter sMinZ = Meter.Min(seg.StartZMeters, seg.EndZMeters) - segPad;
                            Meter sMaxZ = Meter.Max(seg.StartZMeters, seg.EndZMeters) + segPad;
                            if (sMaxZ < minZ || sMinZ > maxZ) continue;
                            rawCollected.Add(seg);
                        }
                    }
                }
            }
        }

        if (rawCollected.Count == 0)
            return;

        HashSet<(long, long, long, long)>? seenKeys = (tx0 != tx1 || tz0 != tz1 || multiMacro)
            ? new HashSet<(long, long, long, long)>(rawCollected.Count)
            : null;
        int startDestIdx = destination.Count;

        for (int i = 0; i < rawCollected.Count; i++)
        {
            StreamReachSegment seg = rawCollected[i];
            Meter ax = seg.StartXMeters;
            Meter az = seg.StartZMeters;
            Meter ay = seg.StartWaterSurfaceMeters;
            Meter aw = seg.StartWidthMeters;
            Meter ad = seg.StartMeanDepthMeters;
            Meter bx = seg.EndXMeters;
            Meter bz = seg.EndZMeters;
            Meter by = seg.EndWaterSurfaceMeters;
            Meter bw = seg.EndWidthMeters;
            Meter bd = seg.EndMeanDepthMeters;

            if (multiMacro)
            {
                SnapEndpointNearSeam(ax, az, ref ay, ref aw, ref ad);
                SnapEndpointNearSeam(bx, bz, ref by, ref bw, ref bd);
                if (by > ay) by = ay;
            }

            if (seenKeys != null)
            {
                long qax = (ax.Meters() * Fraction.Of(2.0)).RoundToLong();
                long qaz = (az.Meters() * Fraction.Of(2.0)).RoundToLong();
                long qbx = (bx.Meters() * Fraction.Of(2.0)).RoundToLong();
                long qbz = (bz.Meters() * Fraction.Of(2.0)).RoundToLong();
                var uKey = (qax < qbx || (qax == qbx && qaz <= qbz))
                    ? (qax, qaz, qbx, qbz)
                    : (qbx, qbz, qax, qaz);
                if (!seenKeys.Add(uKey))
                    continue;
            }

            Fraction segDx = (bx - ax).Meters();
            Fraction segDz = (bz - az).Meters();
            Meter segLen = Meter.Meters((segDx * segDx + segDz * segDz).Sqrt());
            if (segLen < MinSegmentLengthMeters) continue;

            if (_terrain.Hydrology.TryIsPointInStandingLake(ax, az, SampleStage1ErodedMeters(ax, az), checkErodedRim: false)
                && _terrain.Hydrology.TryIsPointInStandingLake(bx, bz, SampleStage1ErodedMeters(bx, bz), checkErodedRim: false))
                continue;

            Meter startChain = seg.StartChainDistMeters;
            Meter endChain = startChain + segLen;
            destination.Add(new StreamReachSegment(
                seg.Kind,
                ax, az, ay, aw, ad,
                bx, bz, by, bw, bd,
                startChain,
                endChain,
                seg.CurrentSpeedMps,
                seg.DischargeM3PerSec,
                ChannelSlope.Max(MinHydSlope, ChannelSlope.Ratio(Meter.Max(Meter.Zero, ay - by) / segLen)),
                seg.FroudeNumber));
        }

        if (multiMacro && destination.Count > startDestIdx)
            PropagateConnectedChainDistances(destination, startDestIdx);
    }

    private void PropagateConnectedChainDistances(List<StreamReachSegment> segs, int startIdx)
    {
        int count = segs.Count - startIdx;
        if (count <= 1) return;

        var startMap = new Dictionary<(long, long), List<int>>(count);
        var nodeWaterY = new Dictionary<(long, long), Meter>(count * 2);
        for (int i = 0; i < count; i++)
        {
            StreamReachSegment s = segs[startIdx + i];
            (long, long) sk = QuantizePointKey(s.StartXMeters, s.StartZMeters);
            (long, long) ek = QuantizePointKey(s.EndXMeters, s.EndZMeters);
            if (!startMap.TryGetValue(sk, out List<int>? list))
            {
                list = new List<int>(2);
                startMap[sk] = list;
            }
            list.Add(i);

            if (!nodeWaterY.TryGetValue(sk, out Meter curSy) || s.StartWaterSurfaceMeters < curSy)
                nodeWaterY[sk] = s.StartWaterSurfaceMeters;
            if (!nodeWaterY.TryGetValue(ek, out Meter curEy) || s.EndWaterSurfaceMeters < curEy)
                nodeWaterY[ek] = s.EndWaterSurfaceMeters;
        }

        var inDeg = new int[count];
        for (int i = 0; i < count; i++)
        {
            StreamReachSegment s = segs[startIdx + i];
            (long, long) ek = QuantizePointKey(s.EndXMeters, s.EndZMeters);
            if (startMap.TryGetValue(ek, out List<int>? outgoing))
            {
                for (int j = 0; j < outgoing.Count; j++)
                {
                    if (outgoing[j] != i)
                        inDeg[outgoing[j]]++;
                }
            }
        }

        var lastInIdx = new int[count];
        Array.Fill(lastInIdx, -1);
        var lastInChain = new Meter[count];
        var processed = new bool[count];
        var queue = new Queue<int>(count);

        for (int i = 0; i < count; i++)
        {
            if (inDeg[i] == 0)
                queue.Enqueue(i);
        }

        int visitedCount = 0;
        while (visitedCount < count)
        {
            if (queue.Count == 0)
            {
                for (int i = 0; i < count; i++)
                {
                    if (!processed[i])
                    {
                        queue.Enqueue(i);
                        break;
                    }
                }
            }

            int iCur = queue.Dequeue();
            if (processed[iCur]) continue;
            processed[iCur] = true;
            visitedCount++;

            StreamReachSegment s = segs[startIdx + iCur];
            (long, long) sk = QuantizePointKey(s.StartXMeters, s.StartZMeters);
            (long, long) ek = QuantizePointKey(s.EndXMeters, s.EndZMeters);
            Meter wyStart = nodeWaterY[sk];
            Meter wyEnd = Meter.Min(nodeWaterY[ek], wyStart);
            if (wyEnd < s.EndWaterSurfaceMeters)
            {
                Meter endBedMin = SampleStage1ErodedMeters(s.EndXMeters, s.EndZMeters) + M0_01;
                if (wyEnd < endBedMin) wyEnd = Meter.Min(wyStart, endBedMin);
            }
            nodeWaterY[ek] = wyEnd;

            Meter curStart = lastInIdx[iCur] >= 0 ? lastInChain[iCur] : s.StartChainDistMeters;
            Meter len = Meter.Max(MinSegmentLengthMeters, s.EndChainDistMeters - s.StartChainDistMeters);
            Meter curEnd = curStart + len;
            segs[startIdx + iCur] = new StreamReachSegment(
                s.Kind,
                s.StartXMeters, s.StartZMeters, wyStart, s.StartWidthMeters, s.StartMeanDepthMeters,
                s.EndXMeters, s.EndZMeters, wyEnd, s.EndWidthMeters, s.EndMeanDepthMeters,
                curStart,
                curEnd,
                s.CurrentSpeedMps,
                s.DischargeM3PerSec,
                ChannelSlope.Max(MinHydSlope, ChannelSlope.Ratio(Meter.Max(Meter.Zero, wyStart - wyEnd) / len)),
                s.FroudeNumber);

            if (startMap.TryGetValue(ek, out List<int>? outgoing))
            {
                for (int j = 0; j < outgoing.Count; j++)
                {
                    int nxt = outgoing[j];
                    if (nxt == iCur || processed[nxt]) continue;
                    if (iCur > lastInIdx[nxt])
                    {
                        lastInIdx[nxt] = iCur;
                        lastInChain[nxt] = curEnd;
                    }
                    inDeg[nxt]--;
                    if (inDeg[nxt] <= 0)
                        queue.Enqueue(nxt);
                }
            }
        }

        for (int i = 0; i < count; i++)
        {
            StreamReachSegment s = segs[startIdx + i];
            Meter wyS = nodeWaterY[QuantizePointKey(s.StartXMeters, s.StartZMeters)];
            Meter wyE = Meter.Min(wyS, nodeWaterY[QuantizePointKey(s.EndXMeters, s.EndZMeters)]);
            if (wyS != s.StartWaterSurfaceMeters || wyE != s.EndWaterSurfaceMeters)
            {
                Meter len = Meter.Max(MinSegmentLengthMeters, s.EndChainDistMeters - s.StartChainDistMeters);
                segs[startIdx + i] = new StreamReachSegment(
                    s.Kind,
                    s.StartXMeters, s.StartZMeters, wyS, s.StartWidthMeters, s.StartMeanDepthMeters,
                    s.EndXMeters, s.EndZMeters, wyE, s.EndWidthMeters, s.EndMeanDepthMeters,
                    s.StartChainDistMeters, s.EndChainDistMeters,
                    s.CurrentSpeedMps, s.DischargeM3PerSec,
                    ChannelSlope.Max(MinHydSlope, ChannelSlope.Ratio(Meter.Max(Meter.Zero, wyS - wyE) / len)),
                    s.FroudeNumber);
            }
        }
    }

    public NearestStreamSample FindNearestStream(
        Meter xMeters,
        Meter zMeters,
        Meter maxSearchRadiusMeters)
    {
        if (maxSearchRadiusMeters < Meter.Zero)
            return NearestStreamSample.None;

        Meter pad = maxSearchRadiusMeters + Meter.Create(4.0);
        if (!HasChannelNearPoint(xMeters, zMeters, pad + M32_0))
            return NearestStreamSample.None;

        int mx0 = WorldToMesoTileCoord(xMeters - pad);
        int mx1 = WorldToMesoTileCoord(xMeters + pad);
        int mz0 = WorldToMesoTileCoord(zMeters - pad);
        int mz1 = WorldToMesoTileCoord(zMeters + pad);
        int tx0 = WorldToLocalTileCoord(xMeters - pad);
        int tx1 = WorldToLocalTileCoord(xMeters + pad);
        int tz0 = WorldToLocalTileCoord(zMeters - pad);
        int tz1 = WorldToLocalTileCoord(zMeters + pad);

        Fraction maxR = maxSearchRadiusMeters.Meters();
        Fraction bestDistSq = maxR * maxR;
        bool found = false;
        DischargeM3PerSec bestQ = DischargeM3PerSec.Zero;
        SpeedMps bestSpeed = SpeedMps.Zero;
        FroudeNumber bestFroude = FroudeNumber.Zero;
        Meter bestWidth = Meter.Zero;

        for (int mz = mz0; mz <= mz1; mz++)
        {
            for (int mx = mx0; mx <= mx1; mx++)
            {
                MacroFlowTile mTile = GetOrBuildMacroFlowTile(mx, mz);
                if (mTile.IsDry) continue;
                for (int tz = tz0; tz <= tz1; tz++)
                {
                    for (int tx = tx0; tx <= tx1; tx++)
                    {
                        StreamReachSegment[] segs = mTile.GetBucketSegments(tx, tz);
                        for (int i = 0; i < segs.Length; i++)
                        {
                            StreamReachSegment seg = segs[i];
                            Fraction abx = (seg.EndXMeters - seg.StartXMeters).Meters();
                            Fraction abz = (seg.EndZMeters - seg.StartZMeters).Meters();
                            Fraction abLenSq = abx * abx + abz * abz;
                            Fraction t = abLenSq > F1e_12
                                ? (((xMeters - seg.StartXMeters).Meters() * abx + (zMeters - seg.StartZMeters).Meters() * abz) / abLenSq).Limit01()
                                : Fraction.Zero;
                            Fraction cx = seg.StartXMeters.Meters() + t * abx;
                            Fraction cz = seg.StartZMeters.Meters() + t * abz;
                            Fraction dx = xMeters.Meters() - cx;
                            Fraction dz = zMeters.Meters() - cz;
                            Fraction dSq = dx * dx + dz * dz;
                            if (dSq < bestDistSq)
                            {
                                bestDistSq = dSq;
                                found = true;
                                bestQ = seg.DischargeM3PerSec;
                                bestSpeed = seg.CurrentSpeedMps;
                                bestFroude = seg.FroudeNumber;
                                bestWidth = seg.StartWidthMeters + (seg.EndWidthMeters - seg.StartWidthMeters) * t;
                            }
                        }
                    }
                }
            }
        }

        if (!found)
            return NearestStreamSample.None;

        return new NearestStreamSample(
            true,
            ClassifyStreamKind(bestQ),
            Meter.Meters(bestDistSq.Sqrt()),
            bestQ,
            bestSpeed,
            bestFroude,
            bestWidth);
    }

    internal IReadOnlyList<(Meter XMeters, Meter ZMeters)> SampleSegmentCenterlinesInMacroTile(int macroTileX, int macroTileZ)
    {
        Meter centerX = MacroTileSpanMeters * Fraction.Of(macroTileX);
        Meter centerZ = MacroTileSpanMeters * Fraction.Of(macroTileZ);

        var points = new List<(Meter, Meter)>(300);
        var segs = new List<StreamReachSegment>(512);
        Meter[] radii = { Meter.Create(128.0), Meter.Create(256.0), Meter.Create(384.0), Meter.Create(512.0) };
        for (int r = 0; r < radii.Length; r++)
        {
            Meter halfWin = radii[r];
            segs.Clear();
            CollectStreamSegmentsInBounds(
                centerX - halfWin, centerZ - halfWin,
                centerX + halfWin, centerZ + halfWin,
                segs);
            if (segs.Count >= 250 || r == radii.Length - 1)
            {
                for (int i = 0; i < segs.Count; i++)
                {
                    StreamReachSegment s = segs[i];
                    Meter mx = (s.StartXMeters + s.EndXMeters) * F0_5;
                    Meter mz = (s.StartZMeters + s.EndZMeters) * F0_5;
                    points.Add((mx, mz));
                }
                break;
            }
        }
        return points;
    }

    private Meter SampleMesoValleyDeltaMeters(Meter xMeters, Meter zMeters)
    {
        int mx = WorldToMesoTileCoord(xMeters);
        int mz = WorldToMesoTileCoord(zMeters);
        ComputeMesoSeamBlend(mx, mz, xMeters, zMeters, out int nmx, out Fraction wx, out int nmz, out Fraction wz);
        if (wx <= Fraction.Zero && wz <= Fraction.Zero)
            return GetOrBuildMesoTile(mx, mz).SampleDeltaAt(xMeters, zMeters);

        ComputeSeamWeights(wx, wz, out Fraction w00, out Fraction w10, out Fraction w01, out Fraction w11);
        Meter d00 = GetOrBuildMesoTile(mx, mz).SampleDeltaAt(xMeters, zMeters);
        Fraction dSum = d00.Meters() * w00;
        if (w10 > Fraction.Zero)
            dSum += GetOrBuildMesoTile(nmx, mz).SampleDeltaAt(xMeters, zMeters).Meters() * w10;
        if (w01 > Fraction.Zero)
            dSum += GetOrBuildMesoTile(mx, nmz).SampleDeltaAt(xMeters, zMeters).Meters() * w01;
        if (w11 > Fraction.Zero)
            dSum += GetOrBuildMesoTile(nmx, nmz).SampleDeltaAt(xMeters, zMeters).Meters() * w11;

        return Meter.Min(Meter.Zero, Meter.Meters(dSum));
    }

    private static LocalFluvialSample BlendSamples(
        in LocalFluvialSample s00,
        in LocalFluvialSample s10,
        in LocalFluvialSample s01,
        in LocalFluvialSample s11,
        Fraction w00, Fraction w10, Fraction w01, Fraction w11)
    {
        Meter surf = Meter.Max(MinElevMeters, BlendMeters(s00.SurfaceElevMeters, s10.SurfaceElevMeters, s01.SurfaceElevMeters, s11.SurfaceElevMeters, w00, w10, w01, w11));
        Meter reg = Meter.Max(Meter.Zero, BlendMeters(s00.RegolithThicknessMeters, s10.RegolithThicknessMeters, s01.RegolithThicknessMeters, s11.RegolithThicknessMeters, w00, w10, w01, w11));
        Meter bed = Meter.Max(MinBedrockElevMeters, surf - reg);
        Meter carve = Meter.Max(Meter.Zero, BlendMeters(s00.BedCarveMeters, s10.BedCarveMeters, s01.BedCarveMeters, s11.BedCarveMeters, w00, w10, w01, w11));
        Fraction wet = BlendFractions(s00.WetnessFrac, s10.WetnessFrac, s01.WetnessFrac, s11.WetnessFrac, w00, w10, w01, w11).Limit01();
        Meter distW = Meter.Max(Meter.Zero, BlendMeters(s00.DistToWaterMeters, s10.DistToWaterMeters, s01.DistToWaterMeters, s11.DistToWaterMeters, w00, w10, w01, w11));
        Meter d50 = Meter.Max(MinD50Meters, BlendMeters(s00.BaseGrainD50Meters, s10.BaseGrainD50Meters, s01.BaseGrainD50Meters, s11.BaseGrainD50Meters, w00, w10, w01, w11));
        Fraction erod = Fraction.Max(Fraction.Zero, BlendFractions(s00.BedrockErodibilityFrac, s10.BedrockErodibilityFrac, s01.BedrockErodibilityFrac, s11.BedrockErodibilityFrac, w00, w10, w01, w11));
        Fraction fracW = BlendFractions(s00.FractureWeaknessFrac, s10.FractureWeaknessFrac, s01.FractureWeaknessFrac, s11.FractureWeaknessFrac, w00, w10, w01, w11).Limit01();

        Fraction chW = Fraction.Zero, wySum = Fraction.Zero, qSum = Fraction.Zero, halfWSum = Fraction.Zero;
        Fraction spdSum = Fraction.Zero, slpSum = Fraction.Zero, frSum = Fraction.Zero, fxSum = Fraction.Zero, fzSum = Fraction.Zero;
        AccumulateChannel(in s00, w00, ref chW, ref wySum, ref qSum, ref halfWSum, ref spdSum, ref slpSum, ref frSum, ref fxSum, ref fzSum);
        AccumulateChannel(in s10, w10, ref chW, ref wySum, ref qSum, ref halfWSum, ref spdSum, ref slpSum, ref frSum, ref fxSum, ref fzSum);
        AccumulateChannel(in s01, w01, ref chW, ref wySum, ref qSum, ref halfWSum, ref spdSum, ref slpSum, ref frSum, ref fxSum, ref fzSum);
        AccumulateChannel(in s11, w11, ref chW, ref wySum, ref qSum, ref halfWSum, ref spdSum, ref slpSum, ref frSum, ref fxSum, ref fzSum);

        Meter waterY = surf;
        Meter depth = Meter.Zero;
        DischargeM3PerSec q = DischargeM3PerSec.Zero;
        Meter halfW = Meter.Zero;
        SpeedMps spd = SpeedMps.Zero;
        ChannelSlope slp = ChannelSlope.Zero;
        FroudeNumber fr = FroudeNumber.Zero;
        Fraction fx = Fraction.Zero;
        Fraction fz = Fraction.Zero;

        bool isPond = false;
        if (chW > Fraction.Zero)
        {
            Meter candWy = Meter.Meters(wySum / chW);
            Meter candDepth = candWy - surf;
            if (candDepth > Meter.Zero && chW >= F0_25)
            {
                waterY = candWy;
                depth = candDepth;
                q = DischargeM3PerSec.M3PerSec(qSum / chW);
                halfW = Meter.Meters(halfWSum / chW);
                spd = SpeedMps.Mps(spdSum / chW);
                slp = ChannelSlope.Ratio(slpSum / chW);
                fr = FroudeNumber.Of(frSum / chW);
                Fraction dfx = fxSum / chW;
                Fraction dfz = fzSum / chW;
                Fraction dlen = (dfx * dfx + dfz * dfz).Sqrt();
                if (dlen > F1e_6) { fx = dfx / dlen; fz = dfz / dlen; }
                wet = Fraction.One;
                Fraction pondW = (s00.IsStandingPond ? w00 : Fraction.Zero)
                    + (s10.IsStandingPond ? w10 : Fraction.Zero)
                    + (s01.IsStandingPond ? w01 : Fraction.Zero)
                    + (s11.IsStandingPond ? w11 : Fraction.Zero);
                isPond = pondW >= F0_5 * chW;
            }
            else
            {
                wet = Fraction.Min(wet, MaxDryBankWetnessFrac);
            }
        }
        else
        {
            wet = Fraction.Min(wet, MaxDryBankWetnessFrac);
        }

        return new LocalFluvialSample(
            surf, reg, bed, q, waterY, depth, halfW,
            fx, fz, wet, carve, distW, spd, slp, fr,
            d50, erod, fracW, isPond);
    }

    private static void AccumulateChannel(
        in LocalFluvialSample s, Fraction w,
        ref Fraction chW, ref Fraction wySum, ref Fraction qSum, ref Fraction halfWSum,
        ref Fraction spdSum, ref Fraction slpSum, ref Fraction frSum, ref Fraction fxSum, ref Fraction fzSum)
    {
        if (w <= Fraction.Zero || !s.IsSubmerged)
            return;
        chW = chW + w;
        wySum = wySum + s.WaterSurfaceMeters.Meters() * w;
        qSum = qSum + s.DischargeM3PerSec.CubicMetersPerSec() * w;
        halfWSum = halfWSum + s.ChannelHalfWidthMeters.Meters() * w;
        spdSum = spdSum + s.CurrentSpeedMps.Mps() * w;
        slpSum = slpSum + s.SlopeFrac.RiseOverRun() * w;
        frSum = frSum + s.FroudeNumber.Number() * w;
        fxSum = fxSum + s.FlowDirX * w;
        fzSum = fzSum + s.FlowDirZ * w;
    }

    private void SnapEndpointNearSeam(Meter px, Meter pz, ref Meter waterY, ref Meter widthM, ref Meter meanDepthM)
    {
        int mx = WorldToMesoTileCoord(px);
        int mz = WorldToMesoTileCoord(pz);
        ComputeAxisSeamBlend(mx, MesoCoreMinMeters(mx), MesoCoreSpanMeters, SeamBlendHalfWidthMeters, px, out _, out Fraction wx);
        ComputeAxisSeamBlend(mz, MesoCoreMinMeters(mz), MesoCoreSpanMeters, SeamBlendHalfWidthMeters, pz, out _, out Fraction wz);
        if (wx <= Fraction.Zero && wz <= Fraction.Zero)
            return;

        LocalFluvialSample s = SampleAtFastHydrology(px, pz);
        if (s.IsSubmerged)
        {
            waterY = s.WaterSurfaceMeters;
            widthM = Meter.Max(MinChannelWidthMeters, s.ChannelHalfWidthMeters * Fraction.Of(2.0));
            meanDepthM = Meter.Max(MinMeanDepthMeters, s.WaterDepthMeters / F1_5);
        }
    }

    private int CurrentMacroCarveRevision
        => _terrain.TopographyProfile == TerrainTopographyProfile.ContinentalDivideSpine
            ? _terrain.MacroWatershed.CarveRevision
            : 0;

    private MesoDrainageTile GetOrBuildMesoTile(int mx, int mz)
    {
        int curRev = CurrentMacroCarveRevision;
        bool added = false;
        if (!_mesoTiles.TryGetValue((mx, mz), out Lazy<MesoDrainageTile>? lazy))
        {
            added = true;
            lazy = _mesoTiles.GetOrAdd(
                (mx, mz),
                key => new Lazy<MesoDrainageTile>(() => MesoDrainageTile.Build(_terrain, key.Mx, key.Mz, CurrentMacroCarveRevision), LazyThreadSafetyMode.ExecutionAndPublication));
        }
        MesoDrainageTile tile = lazy.Value;
        if (curRev != 0 && tile.BuiltCarveRev != curRev)
        {
            if (tile.CarveSigMatches(_terrain))
            {
                tile.BuiltCarveRev = curRev;
            }
            else
            {
                var replacement = new Lazy<MesoDrainageTile>(
                    () => MesoDrainageTile.Build(_terrain, mx, mz, CurrentMacroCarveRevision),
                    LazyThreadSafetyMode.ExecutionAndPublication);
                _mesoTiles.TryUpdate((mx, mz), replacement, lazy);
                tile = _mesoTiles[(mx, mz)].Value;
            }
        }
        if (added)
        {
            tile.LastAccessTick = Stopwatch.GetTimestamp();
            if (_mesoTiles.Count > MaxCachedMesoTiles)
                TrimTileCache(_mesoTiles, _mesoTrimLock, MaxCachedMesoTiles, static t => t.LastAccessTick);
        }
        else
        {
            long nowTick = Stopwatch.GetTimestamp();
            if (nowTick - tile.LastAccessTick >= Stopwatch.Frequency)
                tile.LastAccessTick = nowTick;
        }
        return tile;
    }

    private LocalErosionTile GetOrBuildErosionTile(int tx, int tz)
    {
        int curRev = CurrentMacroCarveRevision;
        bool added = false;
        if (!_erosionTiles.TryGetValue((tx, tz), out Lazy<LocalErosionTile>? lazy))
        {
            added = true;
            lazy = _erosionTiles.GetOrAdd(
                (tx, tz),
                key => new Lazy<LocalErosionTile>(() => BuildErosionTileForCoord(key.Tx, key.Tz), LazyThreadSafetyMode.ExecutionAndPublication));
        }
        LocalErosionTile tile = lazy.Value;
        if (curRev != 0 && tile.BuiltCarveRev != curRev)
        {
            if (tile.CarveSigMatches(_terrain))
            {
                tile.BuiltCarveRev = curRev;
            }
            else
            {
                var replacement = new Lazy<LocalErosionTile>(
                    () => BuildErosionTileForCoord(tx, tz),
                    LazyThreadSafetyMode.ExecutionAndPublication);
                _erosionTiles.TryUpdate((tx, tz), replacement, lazy);
                tile = _erosionTiles[(tx, tz)].Value;
            }
        }
        if (added)
        {
            tile.LastAccessTick = Stopwatch.GetTimestamp();
            if (_erosionTiles.Count > MaxCachedLocalTiles)
                TrimTileCache(_erosionTiles, _erosionTrimLock, MaxCachedLocalTiles, static t => t.LastAccessTick);
        }
        else
        {
            long nowTick = Stopwatch.GetTimestamp();
            if (nowTick - tile.LastAccessTick >= Stopwatch.Frequency)
                tile.LastAccessTick = nowTick;
        }
        return tile;
    }

    private LocalErosionTile BuildErosionTileForCoord(int tx, int tz)
    {
        Meter coreCenterX = LocalTileCoreSpanMeters * (Fraction.Of(tx) + F0_5);
        Meter coreCenterZ = LocalTileCoreSpanMeters * (Fraction.Of(tz) + F0_5);
        MesoDrainageTile meso = GetOrBuildMesoTile(
            WorldToMesoTileCoord(coreCenterX),
            WorldToMesoTileCoord(coreCenterZ));
        return LocalErosionTile.Build(this, _terrain, meso, tx, tz, CurrentMacroCarveRevision);
    }

    private MacroFlowTile GetOrBuildMacroFlowTile(int mx, int mz)
    {
        int curRev = CurrentMacroCarveRevision;
        bool added = false;
        if (!_macroFlowTiles.TryGetValue((mx, mz), out Lazy<MacroFlowTile>? lazy))
        {
            added = true;
            lazy = _macroFlowTiles.GetOrAdd(
                (mx, mz),
                key => new Lazy<MacroFlowTile>(() => BuildMacroFlowTileForCoord(key.Mx, key.Mz), LazyThreadSafetyMode.ExecutionAndPublication));
        }
        MacroFlowTile tile = lazy.Value;
        if (curRev != 0 && tile.BuiltCarveRev != curRev)
        {
            if (tile.CarveSigMatches(_terrain))
            {
                tile.BuiltCarveRev = curRev;
            }
            else
            {
                var replacement = new Lazy<MacroFlowTile>(
                    () => BuildMacroFlowTileForCoord(mx, mz),
                    LazyThreadSafetyMode.ExecutionAndPublication);
                _macroFlowTiles.TryUpdate((mx, mz), replacement, lazy);
                tile = _macroFlowTiles[(mx, mz)].Value;
            }
        }
        if (added)
        {
            tile.LastAccessTick = Stopwatch.GetTimestamp();
            if (_macroFlowTiles.Count > MaxCachedMacroFlowTiles)
                TrimTileCache(_macroFlowTiles, _flowTrimLock, MaxCachedMacroFlowTiles, static t => t.LastAccessTick);
        }
        else
        {
            long nowTick = Stopwatch.GetTimestamp();
            if (nowTick - tile.LastAccessTick >= Stopwatch.Frequency)
                tile.LastAccessTick = nowTick;
        }
        return tile;
    }

    private MacroFlowTile BuildMacroFlowTileForCoord(int mx, int mz)
    {
        MesoDrainageTile meso = GetOrBuildMesoTile(mx, mz);
        return MacroFlowTile.Build(this, _terrain, meso, mx, mz, CurrentMacroCarveRevision);
    }

    private static void TrimTileCache<TKey, TTile>(
        ConcurrentDictionary<TKey, Lazy<TTile>> cache,
        object trimLock,
        int maxCount,
        Func<TTile, long> getTick)
        where TKey : notnull
    {
        if (!Monitor.TryEnter(trimLock)) return;
        try
        {
            if (cache.Count <= maxCount) return;
            var entries = new List<(TKey Key, long Tick)>(cache.Count);
            foreach (var kv in cache)
                if (kv.Value.IsValueCreated)
                    entries.Add((kv.Key, getTick(kv.Value.Value)));
            entries.Sort((a, b) => a.Tick.CompareTo(b.Tick));
            int toRemove = entries.Count - (maxCount * 3 / 4);
            for (int i = 0; i < toRemove; i++)
                cache.TryRemove(entries[i].Key, out _);
        }
        finally
        {
            Monitor.Exit(trimLock);
        }
    }

    private static int WorldToMesoTileCoord(Meter coord)
        => ((coord + MacroTileHalfSpanMeters) / MacroTileSpanMeters).FloorToInt();

    private static Meter MesoCoreMinMeters(int mCoord)
        => MacroTileSpanMeters * Fraction.Of(mCoord) - MacroTileHalfSpanMeters;

    private static int WorldToLocalTileCoord(Meter coord)
        => (coord / LocalTileCoreSpanMeters).FloorToInt();

    private static (long, long) QuantizePointKey(Meter x, Meter z)
        => ((x.Meters() * Fraction.Of(4.0)).RoundToLong(), (z.Meters() * Fraction.Of(4.0)).RoundToLong());

    private static void ComputeSeamBlend(
        int tx, int tz, Meter x, Meter z,
        out int neighborTx, out Fraction weightX,
        out int neighborTz, out Fraction weightZ)
    {
        ComputeAxisSeamBlend(tx, LocalTileCoreSpanMeters * Fraction.Of(tx), LocalTileCoreSpanMeters, SeamBlendHalfWidthMeters, x, out neighborTx, out weightX);
        ComputeAxisSeamBlend(tz, LocalTileCoreSpanMeters * Fraction.Of(tz), LocalTileCoreSpanMeters, SeamBlendHalfWidthMeters, z, out neighborTz, out weightZ);
    }

    private static void ComputeMesoSeamBlend(
        int mx, int mz, Meter x, Meter z,
        out int neighborMx, out Fraction weightX,
        out int neighborMz, out Fraction weightZ)
    {
        ComputeAxisSeamBlend(mx, MesoCoreMinMeters(mx), MesoCoreSpanMeters, MesoSeamBlendHalfWidthMeters, x, out neighborMx, out weightX);
        ComputeAxisSeamBlend(mz, MesoCoreMinMeters(mz), MesoCoreSpanMeters, MesoSeamBlendHalfWidthMeters, z, out neighborMz, out weightZ);
    }

    private static void ComputeAxisSeamBlend(
        int tileCoord, Meter coreMin, Meter coreSpan, Meter halfWidth, Meter coord,
        out int neighborCoord, out Fraction neighborWeight)
    {
        Meter coreMax = coreMin + coreSpan;
        Meter dMin = coord - coreMin;
        if (dMin < halfWidth)
        {
            neighborCoord = tileCoord - 1;
            Fraction t = ((halfWidth - dMin) / (halfWidth * Fraction.Of(2.0))).Limit01();
            neighborWeight = t * t * (Fraction.Of(3.0) - Fraction.Of(2.0) * t);
            return;
        }
        Meter dMax = coreMax - coord;
        if (dMax < halfWidth)
        {
            neighborCoord = tileCoord + 1;
            Fraction t = ((halfWidth - dMax) / (halfWidth * Fraction.Of(2.0))).Limit01();
            neighborWeight = t * t * (Fraction.Of(3.0) - Fraction.Of(2.0) * t);
            return;
        }
        neighborCoord = tileCoord;
        neighborWeight = Fraction.Zero;
    }

    private static void ComputeSeamWeights(
        Fraction wx, Fraction wz,
        out Fraction w00, out Fraction w10, out Fraction w01, out Fraction w11)
    {
        Fraction invWx = Fraction.One - wx;
        Fraction invWz = Fraction.One - wz;
        w00 = invWx * invWz;
        w10 = wx * invWz;
        w01 = invWx * wz;
        w11 = wx * wz;
    }

    private static WaterKind ClassifyStreamKind(DischargeM3PerSec qBase)
        => qBase >= RiverBaseQM3PerSec
            ? WaterKind.River
            : (qBase >= CreekBaseQM3PerSec ? WaterKind.Creek : WaterKind.Rill);

    private static Fraction ComputeAlpineRunoffBlend(TerrainField terrain, Meter localElevMeters)
    {
        if (terrain.IsTrueScaleRockies)
        {
            Meter aslM = terrain.Geology.SampleEffectiveAslMeters(localElevMeters);
            return ModelMath.SmoothStep(TrueRockiesAlpineElevLowAslMeters, TrueRockiesAlpineElevHighAslMeters, aslM);
        }
        return ModelMath.SmoothStep(AlpineElevLowMeters, AlpineElevHighMeters, localElevMeters);
    }

    private static Meter SamplePostMacroMeters(TerrainField terrain, Meter wx, Meter wz)
    {
        Meter r = terrain.RawElevationAt(wx, wz);
        Meter md = terrain.SampleMacroCarveOffsetMeters(wx, wz);
        return Meter.Max(MinElevMeters, r + md);
    }

    private static Meter[] ComputeCarveSig3x3(TerrainField terrain, Meter minX, Meter minZ, Meter maxX, Meter maxZ)
    {
        var sig = new Meter[9];
        if (terrain.TopographyProfile != TerrainTopographyProfile.ContinentalDivideSpine)
            return sig;
        Meter cx = (minX + maxX) * F0_5;
        Meter cz = (minZ + maxZ) * F0_5;
        Meter hx = (maxX - minX) * F0_25;
        Meter hz = (maxZ - minZ) * F0_25;
        int k = 0;
        for (int j = -1; j <= 1; j++)
            for (int i = -1; i <= 1; i++)
                sig[k++] = terrain.SampleMacroCarveOffsetMeters(cx + hx * Fraction.Of(i), cz + hz * Fraction.Of(j));
        return sig;
    }

    private static bool CarveSigMatches(TerrainField terrain, Meter minX, Meter minZ, Meter maxX, Meter maxZ, Meter[] sig)
    {
        if (terrain.TopographyProfile != TerrainTopographyProfile.ContinentalDivideSpine)
            return true;
        Meter cx = (minX + maxX) * F0_5;
        Meter cz = (minZ + maxZ) * F0_5;
        Meter hx = (maxX - minX) * F0_25;
        Meter hz = (maxZ - minZ) * F0_25;
        int k = 0;
        for (int j = -1; j <= 1; j++)
            for (int i = -1; i <= 1; i++)
                if (terrain.SampleMacroCarveOffsetMeters(cx + hx * Fraction.Of(i), cz + hz * Fraction.Of(j)) != sig[k++])
                    return false;
        return true;
    }

    private static Meter BlendMeters(Meter a, Meter b, Meter c, Meter d, Fraction wa, Fraction wb, Fraction wc, Fraction wd)
        => Meter.Meters(a.Meters() * wa + b.Meters() * wb + c.Meters() * wc + d.Meters() * wd);

    private static Fraction BlendFractions(Fraction a, Fraction b, Fraction c, Fraction d, Fraction wa, Fraction wb, Fraction wc, Fraction wd)
        => a * wa + b * wb + c * wc + d * wd;

    private static void RunPriorityFlood(
        int gridW, int gridH,
        int worldGx0, int worldGz0,
        Meter[] zSurf, bool[] isOutletBoundary, Meter[] outletFloor,
        Meter[] filled, bool[] visited, int[] popOrder,
        int[] heapIdx, Meter[] heapKey, long[] heapTie,
        out int popCount)
    {
        int n = gridW * gridH;
        int heapCount = 0;
        for (int i = 0; i < n; i++)
        {
            bool isOut = isOutletBoundary[i];
            visited[i] = isOut;
            filled[i] = isOut ? Meter.Max(zSurf[i], outletFloor[i]) : zSurf[i];
            if (isOut)
            {
                long tie = ((long)(worldGz0 + i / gridW) << 32) | (uint)(worldGx0 + i % gridW);
                HeapPush(heapIdx, heapKey, heapTie, ref heapCount, i, filled[i], tie);
            }
        }

        popCount = 0;
        while (heapCount > 0)
        {
            HeapPop(heapIdx, heapKey, heapTie, ref heapCount, out int cur, out Meter curF);
            popOrder[popCount++] = cur;
            int cx = cur % gridW;
            int cz = cur / gridW;
            for (int d = 0; d < 8; d++)
            {
                int nx = cx + Dx8[d];
                int nz = cz + Dz8[d];
                if ((uint)nx >= (uint)gridW || (uint)nz >= (uint)gridH) continue;
                int nb = nz * gridW + nx;
                if (visited[nb]) continue;
                visited[nb] = true;
                Meter minNext = curF + PriorityFloodEpsMeters;
                Meter zNb = zSurf[nb];
                filled[nb] = zNb <= minNext ? minNext : zNb;
                long tie = ((long)(worldGz0 + nz) << 32) | (uint)(worldGx0 + nx);
                HeapPush(heapIdx, heapKey, heapTie, ref heapCount, nb, filled[nb], tie);
            }
        }
    }

    private static void HeapPush(int[] heapIdx, Meter[] heapKey, long[] heapTie, ref int count, int idx, Meter key, long tie)
    {
        int pos = count++;
        while (pos > 0)
        {
            int par = (pos - 1) >> 1;
            if (heapKey[par] < key || (heapKey[par] == key && heapTie[par] <= tie)) break;
            heapIdx[pos] = heapIdx[par];
            heapKey[pos] = heapKey[par];
            heapTie[pos] = heapTie[par];
            pos = par;
        }
        heapIdx[pos] = idx;
        heapKey[pos] = key;
        heapTie[pos] = tie;
    }

    private static void HeapPop(int[] heapIdx, Meter[] heapKey, long[] heapTie, ref int count, out int idx, out Meter key)
    {
        idx = heapIdx[0];
        key = heapKey[0];
        int last = --count;
        if (last <= 0) return;
        int lastIdx = heapIdx[last];
        Meter lastKey = heapKey[last];
        long lastTie = heapTie[last];
        int pos = 0;
        while (true)
        {
            int left = (pos << 1) + 1;
            if (left >= count) break;
            int right = left + 1;
            int smallest = (right < count && (heapKey[right] < heapKey[left] || (heapKey[right] == heapKey[left] && heapTie[right] < heapTie[left]))) ? right : left;
            if (heapKey[smallest] > lastKey || (heapKey[smallest] == lastKey && heapTie[smallest] >= lastTie)) break;
            heapIdx[pos] = heapIdx[smallest];
            heapKey[pos] = heapKey[smallest];
            heapTie[pos] = heapTie[smallest];
            pos = smallest;
        }
        heapIdx[pos] = lastIdx;
        heapKey[pos] = lastKey;
        heapTie[pos] = lastTie;
    }

    private static bool IsMesoCellInLocalTile(
        int mgx, int mgz,
        Meter mesoMinX, Meter mesoMinZ, Meter mesoCell,
        Meter originX, Meter originZ, Meter maxX, Meter maxZ, Meter dx)
    {
        Meter cx = mesoMinX + mesoCell * (Fraction.Of(mgx) + F0_5);
        Meter cz = mesoMinZ + mesoCell * (Fraction.Of(mgz) + F0_5);
        return cx >= originX + dx && cx <= maxX - dx && cz >= originZ + dx && cz <= maxZ - dx;
    }

    private static int FindLowestLocalCellInMesoCell(
        int mgx, int mgz,
        Meter mesoMinX, Meter mesoMinZ, Meter mesoCell,
        Meter originX, Meter originZ, Meter dx, int gridW, int gridH, Meter[] zSurf)
    {
        Meter cellCenterX = mesoMinX + mesoCell * (Fraction.Of(mgx) + F0_5);
        Meter cellCenterZ = mesoMinZ + mesoCell * (Fraction.Of(mgz) + F0_5);
        Meter halfMeso = mesoCell * F0_5;
        int lMinX = Math.Max(2, ((cellCenterX - halfMeso - originX) / dx).FloorToInt());
        int lMaxX = Math.Min(gridW - 3, ((cellCenterX + halfMeso - originX) / dx).CeilingToInt());
        int lMinZ = Math.Max(2, ((cellCenterZ - halfMeso - originZ) / dx).FloorToInt());
        int lMaxZ = Math.Min(gridH - 3, ((cellCenterZ + halfMeso - originZ) / dx).CeilingToInt());
        int bestIdx = Math.Clamp((lMinZ + lMaxZ) / 2, 2, gridH - 3) * gridW + Math.Clamp((lMinX + lMaxX) / 2, 2, gridW - 3);
        Meter bestZ = zSurf[bestIdx];
        for (int lz = lMinZ; lz <= lMaxZ; lz++)
        {
            int lRow = lz * gridW;
            for (int lx = lMinX; lx <= lMaxX; lx++)
            {
                int li = lRow + lx;
                if (zSurf[li] < bestZ) { bestZ = zSurf[li]; bestIdx = li; }
            }
        }
        return bestIdx;
    }

    private static int FindLowestEdgeLocalCellInMesoCell(
        int mgx, int mgz, int rgx, int rgz,
        Meter mesoMinX, Meter mesoMinZ, Meter mesoCell,
        Meter originX, Meter originZ, Meter dx, int gridW, int gridH, Meter[] zSurf)
    {
        int dirX = Math.Sign(rgx - mgx);
        int dirZ = Math.Sign(rgz - mgz);
        if (dirX == 0 && dirZ == 0)
            return FindLowestLocalCellInMesoCell(rgx, rgz, mesoMinX, mesoMinZ, mesoCell, originX, originZ, dx, gridW, gridH, zSurf);

        Meter cellCenterX = mesoMinX + mesoCell * (Fraction.Of(rgx) + F0_5);
        Meter cellCenterZ = mesoMinZ + mesoCell * (Fraction.Of(rgz) + F0_5);
        Meter halfMeso = mesoCell * F0_5;
        int lMinX = Math.Max(2, ((cellCenterX - halfMeso - originX) / dx).FloorToInt());
        int lMaxX = Math.Min(gridW - 3, ((cellCenterX + halfMeso - originX) / dx).CeilingToInt());
        int lMinZ = Math.Max(2, ((cellCenterZ - halfMeso - originZ) / dx).FloorToInt());
        int lMaxZ = Math.Min(gridH - 3, ((cellCenterZ + halfMeso - originZ) / dx).CeilingToInt());

        int edgeX = dirX > 0 ? lMinX : lMaxX;
        int edgeZ = dirZ > 0 ? lMinZ : lMaxZ;
        int bestIdx = -1;
        Meter bestZ = Meter.Create(1e12);

        for (int lz = lMinZ; lz <= lMaxZ; lz++)
        {
            int lRow = lz * gridW;
            for (int lx = lMinX; lx <= lMaxX; lx++)
            {
                bool onSharedEdge = (dirX != 0 && lx == edgeX) || (dirZ != 0 && lz == edgeZ);
                if (!onSharedEdge) continue;
                int li = lRow + lx;
                if (zSurf[li] < bestZ) { bestZ = zSurf[li]; bestIdx = li; }
            }
        }

        return bestIdx >= 0
            ? bestIdx
            : FindLowestLocalCellInMesoCell(rgx, rgz, mesoMinX, mesoMinZ, mesoCell, originX, originZ, dx, gridW, gridH, zSurf);
    }

    private static void ConfigureLocalOutletsAndInflows(
        TerrainField terrain,
        MesoDrainageTile meso,
        Meter originX, Meter originZ, Meter maxX, Meter maxZ, Meter dx, int gridW, int gridH,
        Meter[] zSurf,
        DischargeM3PerSec[] inflowQ,
        bool[]? isMesoSeed,
        DischargeM3PerSec[]? mesoSeedBaseQ,
        Meter[]? mesoSeedChainDist,
        bool[] isBoundary,
        bool[] isOutletBoundary,
        Meter[] outletFloor)
    {
        meso.ReadGrid(
            out Meter mesoMinX, out Meter mesoMinZ, out Meter mesoCell, out int mesoGw,
            out DischargeM3PerSec[] mesoQ, out int[] mesoRec, out bool[] mesoChannel,
            out bool[] mesoIsHead, out Meter[] mesoFilled, out Meter[] mesoChainDist);

        int mgMinX = Math.Max(0, ((originX - mesoMinX) / mesoCell).FloorToInt() - 1);
        int mgMaxX = Math.Min(mesoGw - 1, ((maxX - mesoMinX) / mesoCell).FloorToInt() + 1);
        int mgMinZ = Math.Max(0, ((originZ - mesoMinZ) / mesoCell).FloorToInt() - 1);
        int mgMaxZ = Math.Min(mesoGw - 1, ((maxZ - mesoMinZ) / mesoCell).FloorToInt() + 1);
        DischargeM3PerSec minInflowQ = DischargeM3PerSec.M3PerSec(Fraction.Of(0.002));
        Fraction invBf = Fraction.One / BankfullFlowScaleFrac;

        for (int mgz = mgMinZ; mgz <= mgMaxZ; mgz++)
        {
            for (int mgx = mgMinX; mgx <= mgMaxX; mgx++)
            {
                int mIdx = mgz * mesoGw + mgx;
                bool isIn = IsMesoCellInLocalTile(mgx, mgz, mesoMinX, mesoMinZ, mesoCell, originX, originZ, maxX, maxZ, dx);
                if (isIn)
                {
                    if (mesoIsHead[mIdx] && isMesoSeed != null && mesoSeedBaseQ != null && mesoSeedChainDist != null)
                    {
                        int hIdx = FindLowestLocalCellInMesoCell(mgx, mgz, mesoMinX, mesoMinZ, mesoCell, originX, originZ, dx, gridW, gridH, zSurf);
                        isMesoSeed[hIdx] = true;
                        DischargeM3PerSec qbH = mesoQ[mIdx] * invBf;
                        if (qbH > mesoSeedBaseQ[hIdx]) mesoSeedBaseQ[hIdx] = qbH;
                        if (mesoChainDist[mIdx] > mesoSeedChainDist[hIdx]) mesoSeedChainDist[hIdx] = mesoChainDist[mIdx];
                    }
                    continue;
                }

                int mRec = mesoRec[mIdx];
                if (mRec < 0) continue;
                int rgx = mRec % mesoGw;
                int rgz = mRec / mesoGw;
                if (!IsMesoCellInLocalTile(rgx, rgz, mesoMinX, mesoMinZ, mesoCell, originX, originZ, maxX, maxZ, dx))
                    continue;

                DischargeM3PerSec qEnter = mesoQ[mIdx];
                if (qEnter <= minInflowQ && !mesoChannel[mIdx]) continue;

                int bestIdx = FindLowestEdgeLocalCellInMesoCell(
                    mgx, mgz, rgx, rgz, mesoMinX, mesoMinZ, mesoCell, originX, originZ, dx, gridW, gridH, zSurf);
                inflowQ[bestIdx] += qEnter;
                if (mesoChannel[mIdx] && isMesoSeed != null && mesoSeedBaseQ != null && mesoSeedChainDist != null)
                {
                    isMesoSeed[bestIdx] = true;
                    mesoSeedBaseQ[bestIdx] += qEnter * invBf;
                    if (mesoChainDist[mIdx] > mesoSeedChainDist[bestIdx]) mesoSeedChainDist[bestIdx] = mesoChainDist[mIdx];
                }
            }
        }

        int n = gridW * gridH;
        int outletCount = 0;
        var channelExitCoords = new List<(int Gx, int Gz)>(16);
        for (int gz = 0; gz < gridH; gz++)
        {
            Meter wz = originZ + dx * (Fraction.Of(gz) + F0_5);
            for (int gx = 0; gx < gridW; gx++)
            {
                if (gx != 0 && gx != gridW - 1 && gz != 0 && gz != gridH - 1) continue;
                int idx = gz * gridW + gx;
                isBoundary[idx] = true;

                Meter wx = originX + dx * (Fraction.Of(gx) + F0_5);
                int mgx = Math.Clamp(((wx - mesoMinX) / mesoCell).FloorToInt(), 0, mesoGw - 1);
                int mgz = Math.Clamp(((wz - mesoMinZ) / mesoCell).FloorToInt(), 0, mesoGw - 1);
                int mIdxB = mgz * mesoGw + mgx;
                int mRec = mesoRec[mIdxB];
                bool mesoExitsTile = mRec < 0 || !IsMesoCellInLocalTile(mRec % mesoGw, mRec / mesoGw, mesoMinX, mesoMinZ, mesoCell, originX, originZ, maxX, maxZ, dx);

                if (!mesoExitsTile) continue;

                if (mesoChannel[mIdxB])
                {
                    isOutletBoundary[idx] = true;
                    Meter mdExit = meso.CellValleyDeltaAtIndex(mIdxB);
                    Meter zExitTarget = Meter.Max(MinElevMeters, SamplePostMacroMeters(terrain, wx, wz) + mdExit);
                    if (zExitTarget < zSurf[idx])
                        zSurf[idx] = zExitTarget;
                    outletFloor[idx] = zSurf[idx];
                    channelExitCoords.Add((gx, gz));
                    outletCount++;
                }
                else
                {
                    Meter outX = wx + (gx == 0 ? -M16_0 : gx == gridW - 1 ? M16_0 : Meter.Zero);
                    Meter outZ = wz + (gz == 0 ? -M16_0 : gz == gridH - 1 ? M16_0 : Meter.Zero);
                    Meter outPm = SamplePostMacroMeters(terrain, outX, outZ);
                    if (outPm < zSurf[idx])
                    {
                        isOutletBoundary[idx] = true;
                        outletFloor[idx] = Meter.Max(zSurf[idx], mesoFilled[mIdxB]);
                        outletCount++;
                    }
                }
            }
        }

        // Open a ±4-cell (±8 m) tangent collar at channel exits so a meandering 2 m trough never dams at an apron pixel.
        for (int c = 0; c < channelExitCoords.Count; c++)
        {
            (int ex, int ez) = channelExitCoords[c];
            Meter maxCollarZ = zSurf[ez * gridW + ex] + M1_5;
            if (ez == 0 || ez == gridH - 1)
            {
                for (int off = -4; off <= 4; off++)
                {
                    int nx = ex + off;
                    if ((uint)nx >= (uint)gridW) continue;
                    int nb = ez * gridW + nx;
                    if (!isOutletBoundary[nb] && zSurf[nb] <= maxCollarZ)
                    {
                        isOutletBoundary[nb] = true;
                        outletFloor[nb] = zSurf[nb];
                        outletCount++;
                    }
                }
            }
            if (ex == 0 || ex == gridW - 1)
            {
                for (int off = -4; off <= 4; off++)
                {
                    int nz = ez + off;
                    if ((uint)nz >= (uint)gridH) continue;
                    int nb = nz * gridW + ex;
                    if (!isOutletBoundary[nb] && zSurf[nb] <= maxCollarZ)
                    {
                        isOutletBoundary[nb] = true;
                        outletFloor[nb] = zSurf[nb];
                        outletCount++;
                    }
                }
            }
        }

        if (outletCount == 0)
        {
            int minB = 0;
            Meter minBZ = Meter.Create(1e12);
            for (int i = 0; i < n; i++)
            {
                if (isBoundary[i] && zSurf[i] < minBZ) { minBZ = zSurf[i]; minB = i; }
            }
            isOutletBoundary[minB] = true;
            outletFloor[minB] = zSurf[minB];
        }
    }

    private static void GetGodotAlignedTriangle(
        Meter wx, Meter wz, Meter originX, Meter originZ, Meter dx, int side, Meter[] zSurf,
        out int ia, out int ib, out int ic,
        out Fraction ba, out Fraction bb, out Fraction bc,
        out int i00, out int i10, out int i01, out int i11,
        out Fraction tx, out Fraction tz)
    {
        Fraction fx = (wx - originX) / dx - F0_5;
        Fraction fz = (wz - originZ) / dx - F0_5;
        int x0 = Math.Clamp(fx.FloorToInt(), 0, side - 2);
        int z0 = Math.Clamp(fz.FloorToInt(), 0, side - 2);
        tx = (fx - Fraction.Of(x0)).Limit01();
        tz = (fz - Fraction.Of(z0)).Limit01();

        i00 = z0 * side + x0;
        i10 = i00 + 1;
        i01 = i00 + side;
        i11 = i01 + 1;

        Meter mAD = Meter.Max(zSurf[i00], zSurf[i11]);
        Meter mBC = Meter.Max(zSurf[i10], zSurf[i01]);
        bool diag00To11 = mAD != mBC ? (mAD < mBC) : ((zSurf[i00] + zSurf[i11]) <= (zSurf[i10] + zSurf[i01]));
        if (diag00To11)
        {
            if (tx >= tz)
            {
                ia = i00; ib = i10; ic = i11;
                ba = Fraction.One - tx; bb = tx - tz; bc = tz;
            }
            else
            {
                ia = i00; ib = i11; ic = i01;
                ba = Fraction.One - tz; bb = tx; bc = tz - tx;
            }
        }
        else
        {
            if (tx + tz <= Fraction.One)
            {
                ia = i00; ib = i10; ic = i01;
                ba = Fraction.One - tx - tz; bb = tx; bc = tz;
            }
            else
            {
                ia = i10; ib = i11; ic = i01;
                ba = Fraction.One - tz; bb = tx + tz - Fraction.One; bc = Fraction.One - tx;
            }
        }
    }

    private sealed class MesoDrainageTile
    {
        private readonly Meter _minX;
        private readonly Meter _minZ;
        private readonly Meter _maxX;
        private readonly Meter _maxZ;
        private readonly Meter _cellSize;
        private readonly int _gridW;
        private readonly DischargeM3PerSec[] _dischargeQ;
        private readonly int[] _receiver;
        private readonly bool[] _isChannel;
        private readonly bool[] _hasChannelWithin32m;
        private readonly bool[] _isChannelHead;
        private readonly Meter[] _valleyDelta;
        private readonly Meter[] _filled;
        private readonly Meter[] _chainDist;
        private readonly Meter[] _carveSig;
        public int BuiltCarveRev;
        public long LastAccessTick;

        private MesoDrainageTile(
            Meter minX, Meter minZ, Meter maxX, Meter maxZ, Meter cellSize, int gridW,
            DischargeM3PerSec[] dischargeQ, int[] receiver, bool[] isChannel, bool[] isChannelHead,
            Meter[] valleyDelta, Meter[] filled, Meter[] chainDist, Meter[] carveSig, int carveRev)
        {
            _minX = minX;
            _minZ = minZ;
            _maxX = maxX;
            _maxZ = maxZ;
            _cellSize = cellSize;
            _gridW = gridW;
            _dischargeQ = dischargeQ;
            _receiver = receiver;
            _isChannel = isChannel;
            _isChannelHead = isChannelHead;
            _valleyDelta = valleyDelta;
            _filled = filled;
            _chainDist = chainDist;
            _carveSig = carveSig;
            BuiltCarveRev = carveRev;

            // Precompute exact channel proximity mask matching MacroFlowTile's corridor dilation so HasChannelNear32m is O(1).
            var near32 = new bool[gridW * gridW];
            for (int gz = 0; gz < gridW; gz++)
            {
                int row = gz * gridW;
                for (int gx = 0; gx < gridW; gx++)
                {
                    if (!isChannel[row + gx]) continue;
                    DischargeM3PerSec mqCell = dischargeQ[row + gx];
                    // mesoQ is bankfull (~3.2x base Q): dilate beyond ±32 m only for genuinely wide trunk rivers
                    // (Q_base >= 31 m^3/s -> W >= 15 m; Q_base >= 62 m^3/s -> W >= 22 m braided corridors).
                    int padMeso = mqCell >= DischargeM3PerSec.M3PerSec(Fraction.Of(200.0))
                        ? 4
                        : (mqCell >= DischargeM3PerSec.M3PerSec(Fraction.Of(100.0)) ? 3 : 2);
                    int z0 = Math.Max(0, gz - padMeso);
                    int z1 = Math.Min(gridW - 1, gz + padMeso);
                    int x0 = Math.Max(0, gx - padMeso);
                    int x1 = Math.Min(gridW - 1, gx + padMeso);
                    for (int nz = z0; nz <= z1; nz++)
                    {
                        int nRow = nz * gridW;
                        for (int nx = x0; nx <= x1; nx++)
                            near32[nRow + nx] = true;
                    }
                }
            }
            _hasChannelWithin32m = near32;
        }

        public bool HasChannelNear32m(Meter wx, Meter wz)
        {
            int gx = Math.Clamp(((wx - _minX) / _cellSize).FloorToInt(), 0, _gridW - 1);
            int gz = Math.Clamp(((wz - _minZ) / _cellSize).FloorToInt(), 0, _gridW - 1);
            return _hasChannelWithin32m[gz * _gridW + gx];
        }

        public bool CarveSigMatches(TerrainField terrain)
            => LocalFluvialErosionField.CarveSigMatches(terrain, _minX, _minZ, _maxX, _maxZ, _carveSig);

        public static MesoDrainageTile Build(TerrainField terrain, int mx, int mz, int carveRev)
        {
            Meter coreMinX = MesoCoreMinMeters(mx);
            Meter coreMinZ = MesoCoreMinMeters(mz);
            Meter minX = coreMinX - MesoApronSpanMeters;
            Meter minZ = coreMinZ - MesoApronSpanMeters;
            Meter totalSpan = MesoCellSizeMeters * Fraction.Of(MesoGridW);
            Meter maxX = minX + totalSpan;
            Meter maxZ = minZ + totalSpan;

            bool isDivideSpine = terrain.TopographyProfile == TerrainTopographyProfile.ContinentalDivideSpine;
            if (isDivideSpine)
            {
                (int cMinX, int cMinZ) = MacroWatershedGrid.WorldToMacroCell(minX - M64_0, minZ - M64_0);
                (int cMaxX, int cMaxZ) = MacroWatershedGrid.WorldToMacroCell(maxX + M64_0, maxZ + M64_0);
                for (int cz = cMinZ; cz <= cMaxZ; cz++)
                {
                    Meter zm = MacroWatershedGrid.MacroCellSizeMeters * Fraction.Of(cz);
                    for (int cx = cMinX; cx <= cMaxX; cx++)
                    {
                        Meter xm = MacroWatershedGrid.MacroCellSizeMeters * Fraction.Of(cx);
                        terrain.EnsureMacroWatershedAt(xm, zm);
                    }
                }
            }

            Meter[] carveSig = ComputeCarveSig3x3(terrain, minX, minZ, maxX, maxZ);

            const int gw = MesoGridW;
            const int n = gw * gw;
            var z = new Meter[n];
            var zGuide = new Meter[n];
            var filled = new Meter[n];
            var visited = new bool[n];
            var isOutletBoundary = new bool[n];
            var outletFloor = new Meter[n];
            var isInflowBorder = new bool[n];
            var q = new DischargeM3PerSec[n];
            var pop = new int[n];
            var rec = new int[n];
            var heapIdx = new int[n + 4];
            var heapKey = new Meter[n + 4];
            var heapTie = new long[n + 4];
            AreaM2 mesoCellArea = AreaM2.FromRect(MesoCellSizeMeters, MesoCellSizeMeters);
            SpeedMps runoffGainMps = AlpineRunoffRateMps - BaseRunoffRateMps;

            Parallel.For(0, gw, gz =>
            {
                Meter wz = minZ + MesoCellSizeMeters * (Fraction.Of(gz) + F0_5);
                int row = gz * gw;
                for (int gx = 0; gx < gw; gx++)
                {
                    Meter wx = minX + MesoCellSizeMeters * (Fraction.Of(gx) + F0_5);
                    int i = row + gx;
                    Meter pmCenter = SamplePostMacroMeters(terrain, wx, wz);
                    Meter pm = Meter.Min(
                        pmCenter,
                        Meter.Min(
                            Meter.Min(SamplePostMacroMeters(terrain, wx - M4_0, wz - M4_0), SamplePostMacroMeters(terrain, wx + M4_0, wz - M4_0)),
                            Meter.Min(SamplePostMacroMeters(terrain, wx - M4_0, wz + M4_0), SamplePostMacroMeters(terrain, wx + M4_0, wz + M4_0))));
                    z[i] = pm;
                    zGuide[i] = pm;
                    Fraction alpineT = ComputeAlpineRunoffBlend(terrain, pm);
                    SpeedMps rRate = BaseRunoffRateMps + runoffGainMps * alpineT;
                    DischargeM3PerSec cellQ = DischargeM3PerSec.FromRunoff(rRate, mesoCellArea) * BankfullFlowScaleFrac;

                    if (isDivideSpine && (gx == 0 || gx == gw - 1 || gz == 0 || gz == gw - 1))
                    {
                        Meter outX = wx + (gx == 0 ? -M32_0 : gx == gw - 1 ? M32_0 : Meter.Zero);
                        Meter outZ = wz + (gz == 0 ? -M32_0 : gz == gw - 1 ? M32_0 : Meter.Zero);
                        Meter outPm = SamplePostMacroMeters(terrain, outX, outZ);
                        if (outPm > pm)
                        {
                            if (terrain.IsTrueScaleRockies && terrain.VoronoiTerrain is { } voronoi)
                            {
                                DischargeM3PerSec vorQ = voronoi.SampleMeanAnnualDischargeM3PerSec(wx, wz);
                                if (vorQ > DischargeM3PerSec.Zero)
                                {
                                    // Conserve 32 m Voronoi discharge across 2 x 16 m meso border cells (exact 1:1 annual->bankfull).
                                    Fraction mesoPerVoronoiRatio = MesoCellSizeMeters / VoronoiRockiesTerrain.ResampleGridSpacingMeters;
                                    cellQ += vorQ * BankfullFlowScaleFrac * mesoPerVoronoiRatio;
                                    isInflowBorder[i] = true;
                                }
                            }
                            else
                            {
                                DischargeM3PerSec macroQ = terrain.MacroWatershed.SampleMacroDischarge(wx, wz);
                                if (macroQ > DischargeM3PerSec.Zero)
                                {
                                    // Conserve macro discharge across 4 x 16 m meso border cells per 64 m macro sub-cell.
                                    Fraction mesoPerMacroRatio = MesoCellSizeMeters / MacroWatershedGrid.SubCellSizeMeters;
                                    cellQ += macroQ * MacroBasinDrainScaleFrac * BankfullFlowScaleFrac * mesoPerMacroRatio;
                                    isInflowBorder[i] = true;
                                }
                            }
                        }
                    }

                    q[i] = cellQ;
                }
            });

            int nonInflowCount = 0;
            for (int gz = 0; gz < gw; gz++)
            {
                for (int gx = 0; gx < gw; gx++)
                {
                    if (gx == 0 || gx == gw - 1 || gz == 0 || gz == gw - 1)
                    {
                        int i = gz * gw + gx;
                        if (!isInflowBorder[i])
                        {
                            isOutletBoundary[i] = true;
                            outletFloor[i] = z[i];
                            nonInflowCount++;
                        }
                    }
                }
            }
            if (nonInflowCount == 0)
            {
                for (int gz = 0; gz < gw; gz++)
                {
                    for (int gx = 0; gx < gw; gx++)
                    {
                        if (gx == 0 || gx == gw - 1 || gz == 0 || gz == gw - 1)
                        {
                            int i = gz * gw + gx;
                            isInflowBorder[i] = false;
                            isOutletBoundary[i] = true;
                            outletFloor[i] = z[i];
                        }
                    }
                }
            }

            int mesoGx0 = (int)(minX / MesoCellSizeMeters).FloorToInt();
            int mesoGz0 = (int)(minZ / MesoCellSizeMeters).FloorToInt();
            RunPriorityFlood(gw, gw, mesoGx0, mesoGz0, zGuide, isOutletBoundary, outletFloor, filled, visited, pop, heapIdx, heapKey, heapTie, out int popCount);

            var stepDists = new Meter[8];
            for (int d = 0; d < 8; d++)
                stepDists[d] = MesoCellSizeMeters * MfdChannelDistWeights[d];

            var mesoSlope = new Fraction[n];
            for (int k = popCount - 1; k >= 0; k--)
            {
                int i = pop[k];
                int cx = i % gw;
                int cz = i / gw;
                if ((cx == 0 || cx == gw - 1 || cz == 0 || cz == gw - 1) && !isInflowBorder[i])
                {
                    rec[i] = -1;
                    continue;
                }
                int bestR = -1;
                Fraction bestS = Fraction.Zero;
                for (int d = 0; d < 8; d++)
                {
                    int nx = cx + Dx8[d];
                    int nz = cz + Dz8[d];
                    if ((uint)nx >= (uint)gw || (uint)nz >= (uint)gw) continue;
                    int nb = nz * gw + nx;
                    Fraction s = (filled[i] - filled[nb]) / stepDists[d];
                    if (s > bestS)
                    {
                        bestS = s;
                        bestR = nb;
                    }
                }
                rec[i] = bestR;
                mesoSlope[i] = bestS;
                if (bestR >= 0) q[bestR] += q[i];
            }

            var isChannel = new bool[n];
            var channelInCount = new int[n];
            var chainDist = new Meter[n];
            Fraction invBfMeso = Fraction.One / BankfullFlowScaleFrac;
            for (int k = popCount - 1; k >= 0; k--)
            {
                int i = pop[k];
                DischargeM3PerSec qb = q[i] * invBfMeso;
                Fraction s = mesoSlope[i];
                AreaM2 effArea = qb / BaseRunoffRateMps;
                bool init = isChannel[i] || qb >= PerennialBaseQM3PerSec || (qb >= MinRillBaseQM3PerSec && effArea * (s * s) >= ChannelInitAreaSlope2M2 * F0_5);
                if (!init) continue;
                isChannel[i] = true;
                int r = rec[i];
                if (r >= 0)
                {
                    isChannel[r] = true;
                    channelInCount[r]++;
                    int ix = i % gw, iz = i / gw;
                    int rx = r % gw, rz = r / gw;
                    Fraction sx = Fraction.Of(rx - ix);
                    Fraction sz = Fraction.Of(rz - iz);
                    Meter segLen = MesoCellSizeMeters * (sx * sx + sz * sz).Sqrt();
                    if (chainDist[i] + segLen > chainDist[r])
                        chainDist[r] = chainDist[i] + segLen;
                }
            }

            var isChannelHead = new bool[n];
            for (int i = 0; i < n; i++)
                isChannelHead[i] = isChannel[i] && channelInCount[i] == 0;

            // Lightweight 12-step two-layer Fastscape valley-guide pass along channel corridors only.
            // Strips erodible regolith quickly and respects bedrock lithology so adjacent 64 m Stage 1 tiles
            // expose steep fractured bedrock and carve the exact same valley axis.
            WorldYears dtMeso = MesoGuideTotalYears / Fraction.Of(MesoGuideSteps);
            var cellStepDist = new Meter[n];
            var zSoilLimit = new Meter[n];
            var kMesoRock = new ErodibilityPerYear[n];
            Fraction twoMesoD = Fraction.Of(2.0);
            Fraction span2Meso = (MesoCellSizeMeters * twoMesoD).Meters();
            Fraction dxSqMeso = MesoCellSizeMeters.Meters() * MesoCellSizeMeters.Meters();
            Fraction curvBiasMeso = Fraction.Of(1e-6);
            for (int i = 0; i < n; i++)
            {
                int r = rec[i];
                if (r >= 0)
                {
                    int ix = i % gw, iz = i / gw;
                    int rx = r % gw, rz = r / gw;
                    Fraction sx = Fraction.Of(rx - ix);
                    Fraction sz = Fraction.Of(rz - iz);
                    cellStepDist[i] = MesoCellSizeMeters * (sx * sx + sz * sz).Sqrt();
                }
                if (isChannel[i])
                {
                    int ix = i % gw, iz = i / gw;
                    int ix0 = Math.Max(0, ix - 1), ix1 = Math.Min(gw - 1, ix + 1);
                    int iz0 = Math.Max(0, iz - 1), iz1 = Math.Min(gw - 1, iz + 1);
                    Meter eXp = z[iz * gw + ix1], eXm = z[iz * gw + ix0];
                    Meter eZp = z[iz1 * gw + ix], eZm = z[iz0 * gw + ix];
                    Fraction ddx = (eXp.Meters() - eXm.Meters()) / span2Meso;
                    Fraction ddz = (eZp.Meters() - eZm.Meters()) / span2Meso;
                    Fraction sSq = ddx * ddx + ddz * ddz;
                    Fraction lap = ((eXp.Meters() + eXm.Meters() - z[i].Meters() * twoMesoD)
                        + (eZp.Meters() + eZm.Meters() - z[i].Meters() * twoMesoD)) / dxSqMeso;
                    Fraction north = ddz / (sSq + curvBiasMeso).Sqrt();
                    Meter wx = minX + MesoCellSizeMeters * (Fraction.Of(ix) + F0_5);
                    Meter wz = minZ + MesoCellSizeMeters * (Fraction.Of(iz) + F0_5);
                    RockiesGeologySample gs = terrain.Geology.SampleAtPrecomputedSurface(wx, wz, z[i], sSq.Sqrt(), lap, north);
                    zSoilLimit[i] = Meter.Max(MinElevMeters, z[i] - gs.RegolithSoilThicknessMeters);
                    Fraction erodF = Fraction.Of(gs.BedrockErodibilityFactor);
                    kMesoRock[i] = ErodibilityPerYear.PerYear(MesoGuideKPerYear.PerYear() * erodF * (Fraction.One + gs.FractureWeaknessFrac * F0_5));
                }
            }

            for (int step = 0; step < MesoGuideSteps; step++)
            {
                for (int k = 0; k < popCount; k++)
                {
                    int i = pop[k];
                    if (!isChannel[i] || isOutletBoundary[i]) continue;
                    int r = rec[i];
                    if (r < 0) continue;
                    AreaM2 effArea = (q[i] * invBfMeso) / BaseRunoffRateMps;
                    Fraction areaOverStep = effArea.SqrtMeters() / cellStepDist[i];
                    if (zGuide[i] > zSoilLimit[i])
                    {
                        Fraction alphaS = (MesoSoilGuideKPerYear * dtMeso) * areaOverStep;
                        Meter zNextS = Meter.Meters((zGuide[i].Meters() + alphaS * zGuide[r].Meters()) / (Fraction.One + alphaS));
                        zNextS = Meter.Max(zSoilLimit[i], zNextS);
                        if (zNextS < zGuide[i])
                            zGuide[i] = Meter.Max(MinElevMeters, zNextS);
                    }
                    else
                    {
                        Fraction alphaR = (kMesoRock[i] * dtMeso) * areaOverStep;
                        Meter zNextR = Meter.Meters((zGuide[i].Meters() + alphaR * zGuide[r].Meters()) / (Fraction.One + alphaR));
                        if (zNextR < zGuide[i])
                            zGuide[i] = Meter.Max(MinElevMeters, zNextR);
                    }
                }
            }

            var valleyDelta = new Meter[n];
            var baseCenterDepth = new Meter[n];
            for (int i = 0; i < n; i++)
            {
                if (!isChannel[i]) continue;
                // Carve bankfull-consistent alluvial channels directly from bankfull discharge q[i]
                // (1.85x baseflow) + Holocene cutbank freeboard so rivers and creeks convey both mean
                // and seasonal snowmelt flows cleanly in-bank without spilling onto flat valley floors.
                ChannelSlope hydSlope = ChannelSlope.Max(MinHydSlope, ChannelSlope.Ratio(mesoSlope[i]));
                HydrologyField.SolveOpenChannelHydraulics(q[i], hydSlope, out _, out _, out Meter bankfullCenterDepthM, out _, out _, out _);
                Meter bankfullCarveDepthM = bankfullCenterDepthM * BankfullFreeboardScaleFrac;
                baseCenterDepth[i] = bankfullCarveDepthM;
                Meter zAlluvialTarget = Meter.Max(MinElevMeters, filled[i] - bankfullCarveDepthM);
                Meter zTarget = Meter.Min(zGuide[i], zAlluvialTarget);
                if (zTarget < z[i])
                {
                    zGuide[i] = zTarget;
                    valleyDelta[i] = zTarget - z[i];
                }
            }

            // Feather channel-bed incision mildly into immediate floodplain neighbors for gentle creeks/rivers
            // (>= 0.10 m3/s, <= 0.6% slope) while preserving crisp recessed cutbanks that contain bankfull flow.
            Fraction bankFeather = Fraction.Of(0.22);
            Fraction flatRiverSlopeCap = Fraction.Of(0.006);
            for (int i = 0; i < n; i++)
            {
                if (!isChannel[i] || q[i] * invBfMeso < CreekBaseQM3PerSec || mesoSlope[i] > flatRiverSlopeCap || valleyDelta[i] >= Meter.Zero)
                    continue;
                int ix = i % gw, iz = i / gw;
                Meter maxBankZ = z[i] + baseCenterDepth[i] + M0_25;
                Meter shareDelta = valleyDelta[i] * bankFeather;
                for (int d = 0; d < 8; d++)
                {
                    int nx = ix + Dx8[d];
                    int nz = iz + Dz8[d];
                    if ((uint)nx >= (uint)gw || (uint)nz >= (uint)gw) continue;
                    int nb = nz * gw + nx;
                    if (z[nb] <= maxBankZ && shareDelta < valleyDelta[nb])
                        valleyDelta[nb] = shareDelta;
                }
            }

            // Recompute global filled surface on guided terrain for non-channel outlet sill clamping.
            RunPriorityFlood(gw, gw, mesoGx0, mesoGz0, zGuide, isOutletBoundary, outletFloor, filled, visited, pop, heapIdx, heapKey, heapTie, out _);

            return new MesoDrainageTile(
                minX, minZ, maxX, maxZ, MesoCellSizeMeters, gw,
                q, rec, isChannel, isChannelHead, valleyDelta, filled, chainDist, carveSig, carveRev);
        }

        public Meter SampleDeltaAt(Meter wx, Meter wz)
        {
            Fraction fx = (wx - _minX) / _cellSize - F0_5;
            Fraction fz = (wz - _minZ) / _cellSize - F0_5;
            int x0 = Math.Clamp(fx.FloorToInt(), 0, _gridW - 2);
            int z0 = Math.Clamp(fz.FloorToInt(), 0, _gridW - 2);
            Fraction tx = (fx - Fraction.Of(x0)).Limit01();
            Fraction tz = (fz - Fraction.Of(z0)).Limit01();
            int i00 = z0 * _gridW + x0;
            Meter d00 = _valleyDelta[i00];
            Meter d10 = _valleyDelta[i00 + 1];
            Meter d01 = _valleyDelta[i00 + _gridW];
            Meter d11 = _valleyDelta[i00 + _gridW + 1];
            if (d00 == Meter.Zero && d10 == Meter.Zero && d01 == Meter.Zero && d11 == Meter.Zero)
                return Meter.Zero;

            Fraction invTx = Fraction.One - tx;
            Fraction invTz = Fraction.One - tz;
            return Meter.Min(Meter.Zero, BlendMeters(d00, d10, d01, d11, invTx * invTz, tx * invTz, invTx * tz, tx * tz));
        }

        public bool HasActivityInBounds(Meter minX, Meter minZ, Meter maxX, Meter maxZ, DischargeM3PerSec minQ, bool channelsOnly)
        {
            int gx0 = Math.Clamp(((minX - _minX) / _cellSize).FloorToInt(), 0, _gridW - 1);
            int gx1 = Math.Clamp(((maxX - _minX) / _cellSize).FloorToInt(), 0, _gridW - 1);
            int gz0 = Math.Clamp(((minZ - _minZ) / _cellSize).FloorToInt(), 0, _gridW - 1);
            int gz1 = Math.Clamp(((maxZ - _minZ) / _cellSize).FloorToInt(), 0, _gridW - 1);
            for (int gz = gz0; gz <= gz1; gz++)
            {
                int row = gz * _gridW;
                for (int gx = gx0; gx <= gx1; gx++)
                {
                    int idx = row + gx;
                    if (_isChannel[idx] || (!channelsOnly && _dischargeQ[idx] >= minQ))
                        return true;
                }
            }
            return false;
        }

        internal Meter CellValleyDeltaAtIndex(int mIdx) => _valleyDelta[mIdx];

        internal void ReadGrid(
            out Meter minX, out Meter minZ, out Meter cellSize, out int gridW,
            out DischargeM3PerSec[] dischargeQ, out int[] receiver, out bool[] isChannel,
            out bool[] isChannelHead, out Meter[] filled, out Meter[] chainDist)
        {
            minX = _minX;
            minZ = _minZ;
            cellSize = _cellSize;
            gridW = _gridW;
            dischargeQ = _dischargeQ;
            receiver = _receiver;
            isChannel = _isChannel;
            isChannelHead = _isChannelHead;
            filled = _filled;
            chainDist = _chainDist;
        }
    }

    /// <summary>Stage 1 (2 m): 30-step SPACE two-layer erosion + incision-localized nonlinear hillslope diffusion.</summary>
    private sealed class LocalErosionTile
    {
        private readonly TerrainField? _dryTerrain;
        private readonly Meter _originX;
        private readonly Meter _originZ;
        private readonly Meter _dx;
        private readonly int _side;
        private readonly Meter[] _zSurf;
        private readonly Meter[] _hReg;
        private readonly Meter[] _zBedrock;
        private readonly Meter[] _d50;
        private readonly Fraction[] _erod;
        private readonly Fraction[] _fracW;
        private readonly Meter _sigMinX;
        private readonly Meter _sigMinZ;
        private readonly Meter _sigMaxX;
        private readonly Meter _sigMaxZ;
        private readonly Meter[] _carveSig;
        public int BuiltCarveRev;
        public long LastAccessTick;

        private LocalErosionTile(TerrainField dryTerrain, Meter minX, Meter minZ, Meter maxX, Meter maxZ, Meter[] carveSig, int carveRev)
        {
            _dryTerrain = dryTerrain;
            _zSurf = Array.Empty<Meter>();
            _hReg = Array.Empty<Meter>();
            _zBedrock = Array.Empty<Meter>();
            _d50 = Array.Empty<Meter>();
            _erod = Array.Empty<Fraction>();
            _fracW = Array.Empty<Fraction>();
            _sigMinX = minX; _sigMinZ = minZ; _sigMaxX = maxX; _sigMaxZ = maxZ;
            _carveSig = carveSig; BuiltCarveRev = carveRev;
        }

        private LocalErosionTile(
            Meter originX, Meter originZ, Meter dx, int side,
            Meter[] zSurf, Meter[] hReg, Meter[] zBedrock, Meter[] d50, Fraction[] erod, Fraction[] fracW,
            Meter minX, Meter minZ, Meter maxX, Meter maxZ, Meter[] carveSig, int carveRev)
        {
            _dryTerrain = null;
            _originX = originX; _originZ = originZ; _dx = dx; _side = side;
            _zSurf = zSurf; _hReg = hReg; _zBedrock = zBedrock; _d50 = d50; _erod = erod; _fracW = fracW;
            _sigMinX = minX; _sigMinZ = minZ; _sigMaxX = maxX; _sigMaxZ = maxZ;
            _carveSig = carveSig; BuiltCarveRev = carveRev;
        }

        public bool CarveSigMatches(TerrainField terrain)
            => LocalFluvialErosionField.CarveSigMatches(terrain, _sigMinX, _sigMinZ, _sigMaxX, _sigMaxZ, _carveSig);

        private sealed class DryHillsideScratch
        {
            public readonly Meter[] PmPad = new Meter[(DryGridW + 2) * (DryGridW + 2)];
            public readonly Meter[] ZBedrock = new Meter[DryGridW * DryGridW];
            public readonly Meter[] HReg = new Meter[DryGridW * DryGridW];
            public readonly Meter[] ZSurf = new Meter[DryGridW * DryGridW];
            public readonly Meter[] D50 = new Meter[DryGridW * DryGridW];
            public readonly Fraction[] BedrockErodFactor = new Fraction[DryGridW * DryGridW];
            public readonly Fraction[] FractureWeakness = new Fraction[DryGridW * DryGridW];
            public readonly Meter[] WeathRateMeters = new Meter[DryGridW * DryGridW];
            public readonly Fraction[] BulkRetention = new Fraction[DryGridW * DryGridW];
            public readonly Fraction[] HillDiffRatioCell = new Fraction[DryGridW * DryGridW];
            public readonly Fraction[] DRegAccum = new Fraction[DryGridW * DryGridW];
        }

        [ThreadStatic]
        private static DryHillsideScratch? _dryScratch;

        public static LocalErosionTile Build(LocalFluvialErosionField owner, TerrainField terrain, MesoDrainageTile meso, int tx, int tz, int carveRev)
        {
            Meter coreMinX = LocalTileCoreSpanMeters * Fraction.Of(tx);
            Meter coreMinZ = LocalTileCoreSpanMeters * Fraction.Of(tz);
            Meter coreMaxX = coreMinX + LocalTileCoreSpanMeters;
            Meter coreMaxZ = coreMinZ + LocalTileCoreSpanMeters;
            Meter dx = LocalCellSizeMeters;
            AreaM2 cellArea = AreaM2.FromRect(dx, dx);

            bool isTrueRockies = terrain.TopographyProfile == TerrainTopographyProfile.ContinentalDivideSpine;
            bool hasActivity = meso.HasActivityInBounds(coreMinX - M24_0, coreMinZ - M24_0, coreMaxX + M24_0, coreMaxZ + M24_0, DischargeM3PerSec.Zero, channelsOnly: true);
            if (!hasActivity && !isTrueRockies)
            {
                Meter[] drySig = ComputeCarveSig3x3(terrain, coreMinX, coreMinZ, coreMaxX, coreMaxZ);
                return new LocalErosionTile(terrain, coreMinX, coreMinZ, coreMaxX, coreMaxZ, drySig, carveRev);
            }

            int gridW = hasActivity ? LocalGridW : DryGridW;
            int gridH = gridW;
            int n = gridW * gridH;
            int storeStart = hasActivity ? StoreStart : DryStoreStart;
            Meter apronSpan = hasActivity ? LocalTileApronSpanMeters : DryTileApronSpanMeters;

            Meter originX = coreMinX - apronSpan;
            Meter originZ = coreMinZ - apronSpan;
            Meter maxX = originX + dx * Fraction.Of(gridW);
            Meter maxZ = originZ + dx * Fraction.Of(gridH);

            Meter[] carveSig = ComputeCarveSig3x3(terrain, originX, originZ, maxX, maxZ);

            Meter[] pmPad;
            Meter[] zBedrock;
            Meter[] hReg;
            Meter[] zSurf;
            Meter[] d50;
            Fraction[] bedrockErodFactor;
            Fraction[] fractureWeakness;
            Meter[] weathRateMeters;
            Fraction[] bulkRetention;
            Fraction[] hillDiffRatioCell;
            Fraction[] dRegAccum;

            int padW = gridW + 2;
            if (!hasActivity)
            {
                DryHillsideScratch sc = _dryScratch ??= new DryHillsideScratch();
                pmPad = sc.PmPad;
                zBedrock = sc.ZBedrock;
                hReg = sc.HReg;
                zSurf = sc.ZSurf;
                d50 = sc.D50;
                bedrockErodFactor = sc.BedrockErodFactor;
                fractureWeakness = sc.FractureWeakness;
                weathRateMeters = sc.WeathRateMeters;
                bulkRetention = sc.BulkRetention;
                hillDiffRatioCell = sc.HillDiffRatioCell;
                dRegAccum = sc.DRegAccum;
            }
            else
            {
                pmPad = new Meter[padW * padW];
                zBedrock = new Meter[n];
                hReg = new Meter[n];
                zSurf = new Meter[n];
                d50 = new Meter[n];
                bedrockErodFactor = new Fraction[n];
                fractureWeakness = new Fraction[n];
                weathRateMeters = new Meter[n];
                bulkRetention = new Fraction[n];
                hillDiffRatioCell = new Fraction[n];
                dRegAccum = new Fraction[n];
            }

            // 1. Sample post-macro terrain + hoisted RockiesGeologyField (+ C1 Meso valley guide delta on synthetic profile).
            for (int pz = 0; pz < padW; pz++)
            {
                Meter wz = originZ + dx * (Fraction.Of(pz) - F0_5);
                int pRow = pz * padW;
                for (int px = 0; px < padW; px++)
                {
                    Meter wx = originX + dx * (Fraction.Of(px) - F0_5);
                    pmPad[pRow + px] = SamplePostMacroMeters(terrain, wx, wz);
                }
            }

            RockiesGeologyField.TileLithologyContext lithCtx = terrain.Geology.CreateTileLithologyContext(originX, originZ, maxX, maxZ);

            WorldYears dtYears = TotalYears / Fraction.Of(ErosionSteps);
            WorldYears dtWeath = TotalYears / Fraction.Of(DryHillsideWeatheringSteps);
            WorldYears dtHill = dtYears / Fraction.Of(HillSubstepsPerSpaceStep);
            Meter baseWeathStepMeters = Meter.Meters(SoilProdP0PerYearMeters.Meters() * dtWeath.Years());
            Fraction hillDtOverAreaFrac = dtHill.Years() / cellArea.SquareMeters();
            Meter maxAngleDelta = dx * ReposeSlopeTanFrac;
            Meter hillsideMaxAngleDelta = dx * HillsideReposeSlopeTanFrac;
            Fraction maxHillRatio = Fraction.Of(0.20);
            Fraction maxSlopeRatioSq = Fraction.Of(0.88);
            Fraction hillFluxCapFrac = Fraction.Of(0.20);
            Fraction slumpCapFrac = Fraction.Of(0.22);

            Meter[]? zPostMacro = hasActivity ? new Meter[n] : null;
            DischargeM3PerSec[]? localQ = hasActivity ? new DischargeM3PerSec[n] : null;
            ErodibilityPerYear[]? kRock = hasActivity ? new ErodibilityPerYear[n] : null;

            Meter twoDx = dx * Fraction.Of(2.0);
            Fraction dxSqFrac = dx.Meters() * dx.Meters();
            SpeedMps runoffGainMps = AlpineRunoffRateMps - BaseRunoffRateMps;
            Fraction curvatureBias = Fraction.Of(0.04);
            Fraction solifBaseWeight = Fraction.Of(0.65);
            Fraction solifNorthWeight = Fraction.Of(0.35);

            // Hoist nearby Meso channel cell centers on BOTH wet and dry ContinentalDivideSpine tiles so
            // Pleistocene/Holocene meandering river corridors (<= 28 m, C1-ramped to 1.0 by 44 m) are
            // unobstructed by subaerial bedrock ribs/soil creep while guaranteeing bit-identical wet<->dry seams.
            List<Meter>? mesoChannelCentersX = null;
            List<Meter>? mesoChannelCentersZ = null;
            if (isTrueRockies && meso.HasActivityInBounds(
                originX - ChannelCorridorClearOuterMeters, originZ - ChannelCorridorClearOuterMeters,
                maxX + ChannelCorridorClearOuterMeters, maxZ + ChannelCorridorClearOuterMeters,
                DischargeM3PerSec.Zero, channelsOnly: true))
            {
                mesoChannelCentersX = new List<Meter>(32);
                mesoChannelCentersZ = new List<Meter>(32);
                meso.ReadGrid(out Meter mesoMinX, out Meter mesoMinZ, out Meter mesoCell, out int mesoGw,
                    out _, out _, out bool[] mesoChannelMask, out _, out _, out _);
                int mgMinX = Math.Max(0, ((originX - ChannelCorridorClearOuterMeters - mesoMinX) / mesoCell).FloorToInt());
                int mgMaxX = Math.Min(mesoGw - 1, ((maxX + ChannelCorridorClearOuterMeters - mesoMinX) / mesoCell).FloorToInt());
                int mgMinZ = Math.Max(0, ((originZ - ChannelCorridorClearOuterMeters - mesoMinZ) / mesoCell).FloorToInt());
                int mgMaxZ = Math.Min(mesoGw - 1, ((maxZ + ChannelCorridorClearOuterMeters - mesoMinZ) / mesoCell).FloorToInt());
                for (int mgz = mgMinZ; mgz <= mgMaxZ; mgz++)
                {
                    int mRow = mgz * mesoGw;
                    Meter cz = mesoMinZ + mesoCell * (Fraction.Of(mgz) + F0_5);
                    for (int mgx = mgMinX; mgx <= mgMaxX; mgx++)
                    {
                        if (!mesoChannelMask[mRow + mgx])
                            continue;
                        mesoChannelCentersX.Add(mesoMinX + mesoCell * (Fraction.Of(mgx) + F0_5));
                        mesoChannelCentersZ.Add(cz);
                    }
                }
            }
            Fraction clearOuterSq = ChannelCorridorClearOuterMeters.Meters() * ChannelCorridorClearOuterMeters.Meters();

            for (int gz = 0; gz < gridH; gz++)
            {
                Meter wz = originZ + dx * (Fraction.Of(gz) + F0_5);
                int pRow = (gz + 1) * padW;
                int row = gz * gridW;
                for (int gx = 0; gx < gridW; gx++)
                {
                    Meter wx = originX + dx * (Fraction.Of(gx) + F0_5);
                    int pIdx = pRow + gx + 1;
                    Meter pm = pmPad[pIdx];
                    Meter eXm = pmPad[pIdx - 1];
                    Meter eXp = pmPad[pIdx + 1];
                    Meter eZm = pmPad[pIdx - padW];
                    Meter eZp = pmPad[pIdx + padW];

                    Fraction ddx = (eXp - eXm) / twoDx;
                    Fraction ddz = (eZp - eZm) / twoDx;
                    Fraction slopeMagSq = ddx * ddx + ddz * ddz;
                    Fraction slopeMag = slopeMagSq.Sqrt();
                    Fraction laplacian = ((eXp.Meters() + eXm.Meters() - pm.Meters() * Fraction.Of(2.0))
                        + (eZp.Meters() + eZm.Meters() - pm.Meters() * Fraction.Of(2.0))) / dxSqFrac;
                    Fraction northness = ddz / (slopeMagSq + curvatureBias).Sqrt();

                    terrain.Geology.SampleTileGeologyFast(
                        lithCtx, wx, wz, pm, slopeMag, laplacian, northness,
                        out Meter effAsl,
                        out Meter soil0,
                        out Meter ribBench,
                        out Meter bedrockDip,
                        out Meter grainD50,
                        out Fraction erodF,
                        out Fraction fracW,
                        out Fraction tillW);

                    Meter mCut = Meter.Zero;
                    if (!isTrueRockies)
                    {
                        Meter mesoDelta = owner.SampleMesoValleyDeltaMeters(wx, wz);
                        mCut = Meter.Max(Meter.Zero, -mesoDelta);
                    }
                    Meter soilCut = Meter.Min(soil0, mCut);
                    Meter zInit = Meter.Max(MinElevMeters, pm - mCut);

                    int idx = row + gx;
                    Fraction channelClearMask = Fraction.One;
                    Fraction hillsideMask = Fraction.Zero;
                    if (isTrueRockies)
                    {
                        if (mesoChannelCentersX != null && mesoChannelCentersX.Count > 0)
                        {
                            Fraction minDistSq = clearOuterSq;
                            for (int mc = 0; mc < mesoChannelCentersX.Count; mc++)
                            {
                                Fraction dxC = (wx - mesoChannelCentersX[mc]).Meters();
                                Fraction dzC = (wz - mesoChannelCentersZ![mc]).Meters();
                                Fraction dSq = dxC * dxC + dzC * dzC;
                                if (dSq < minDistSq)
                                    minDistSq = dSq;
                            }
                            if (minDistSq < clearOuterSq)
                            {
                                channelClearMask = ModelMath.SmoothStep(
                                    ChannelCorridorClearInnerMeters,
                                    ChannelCorridorClearOuterMeters,
                                    Meter.Meters(minDistSq.Sqrt()));
                            }
                        }
                        Fraction nonTill = (Fraction.One - tillW).Limit01();
                        hillsideMask = nonTill * channelClearMask * ModelMath.SmoothStep(LithReliefSlopeLowFrac, LithReliefSlopeHighFrac, slopeMag);
                        Meter lithLift = Meter.Meters(ribBench.Meters() * RibBedrockLiftFrac * hillsideMask);
                        Meter faultDip = Meter.Meters(bedrockDip.Meters() * FaultBedrockDipFrac * hillsideMask);
                        Meter ribSoilThin = Meter.Meters(lithLift.Meters() * RibSoilDisplaceFrac);
                        Meter regBase = soil0 - soilCut;
                        hReg[idx] = regBase > MinRibRegolithMeters
                            ? Meter.Max(MinRibRegolithMeters, regBase - ribSoilThin)
                            : regBase;
                        zBedrock[idx] = Meter.Max(MinBedrockElevMeters, zInit - regBase + lithLift - faultDip);
                    }
                    else
                    {
                        hReg[idx] = soil0 - soilCut;
                        zBedrock[idx] = Meter.Max(MinBedrockElevMeters, zInit - hReg[idx]);
                    }
                    zSurf[idx] = zBedrock[idx] + hReg[idx];

                    bedrockErodFactor[idx] = erodF;
                    fractureWeakness[idx] = fracW;
                    d50[idx] = grainD50;

                    if (isTrueRockies)
                    {
                        Fraction lithFactor = (erodF * (Fraction.One + FractureWeathBoostFrac * fracW))
                            .LimitTo(MinLithWeathFactorFrac, MaxLithWeathFactorFrac);
                        Fraction frostRise = ModelMath.SmoothStep(FrostCrackLowAslMeters, FrostCrackPeakAslMeters, effAsl);
                        Fraction frostTaper = Fraction.One - FrostCrackHighTaperFrac * ModelMath.SmoothStep(FrostCrackPeakAslMeters, FrostCrackHighAslMeters, effAsl);
                        Fraction northPos = Fraction.Max(Fraction.Zero, northness);
                        Fraction frostFactor = Fraction.One + FrostCrackPeakBoostFrac * frostRise * frostTaper * (Fraction.One + FrostCrackNorthBiasFrac * northPos);
                        // Alluvial floodplains & thick glacial valley till shield bedrock from subaerial frost weathering.
                        weathRateMeters[idx] = Meter.Meters(baseWeathStepMeters.Meters() * lithFactor * frostFactor * hillsideMask);

                        Fraction cdf = GraniticBaseCdfFrac + GraniticFractureCdfBoostFrac * fracW;
                        bulkRetention[idx] = RockToSoilDensityRatioFrac * (Fraction.One - cdf);

                        Fraction northT = (northness + Fraction.One) * F0_5;
                        Fraction solifT = ModelMath.SmoothStep(SolifluctionLowAslMeters, SolifluctionHighAslMeters, effAsl);
                        Fraction diffM2PerYr = BaseHillslopeDiffusivityM2PerYr.M2PerYear()
                            + NorthAspectDiffusivityGainM2PerYr.M2PerYear() * northT
                            + SolifluctionDiffusivityGainM2PerYr.M2PerYear() * solifT * (solifBaseWeight + solifNorthWeight * northT);
                        hillDiffRatioCell[idx] = diffM2PerYr * hillDtOverAreaFrac * channelClearMask;
                    }

                    if (hasActivity)
                    {
                        zPostMacro![idx] = pm;
                        kRock![idx] = BedrockErodibilityKPerYear * erodF * (Fraction.One + fracW * F0_5);
                        Fraction alpineT = ComputeAlpineRunoffBlend(terrain, pm);
                        SpeedMps rRate = BaseRunoffRateMps + runoffGainMps * alpineT;
                        localQ![idx] = DischargeM3PerSec.FromRunoff(rRate, cellArea) * BankfullFlowScaleFrac;
                    }
                }
            }

            // 2A. Fast dedicated dry-hillside solver for ContinentalDivideSpine tiles without fluvial corridors:
            //     15 Heimsath differential weathering steps + 60 un-gated Roering/solifluction/talus creep sweeps
            //     with constant-gradient Neumann apron borders (exact wet<->dry hillside symmetry, zero Priority-Flood/SPACE).
            if (!hasActivity)
            {
                for (int wStep = 0; wStep < DryHillsideWeatheringSteps; wStep++)
                {
                    ApplyHeimsathDifferentialWeatheringStep(
                        n, zBedrock, hReg, zSurf, weathRateMeters, bulkRetention, null, null, null);
                    for (int hs = 0; hs < DryHillSubstepsPerWeatheringStep; hs++)
                    {
                        RunRoeringHillslopeCreepSubstep(
                            gridW, gridH, dx, hillsideMaxAngleDelta, maxHillRatio, maxSlopeRatioSq,
                            hillFluxCapFrac, slumpCapFrac, hillDiffRatioCell, zBedrock, hReg, zSurf, dRegAccum, null, null, null);
                    }
                }

                return PackStoredTile(
                    coreMinX, coreMinZ, originX, originZ, maxX, maxZ, dx, gridW, storeStart,
                    zSurf, hReg, zBedrock, d50, bedrockErodFactor, fractureWeakness,
                    carveSig, carveRev);
            }

            // 2B. Wet tile: seed shared-border Meso inflows & sill-clamped boundary outlets.
            var inflowQ = new DischargeM3PerSec[n];
            var dischargeQ = new DischargeM3PerSec[n];
            var isBoundary = new bool[n];
            var isOutletBoundary = new bool[n];
            var outletFloor = new Meter[n];
            ConfigureLocalOutletsAndInflows(
                terrain, meso, originX, originZ, maxX, maxZ, dx, gridW, gridH,
                zSurf, inflowQ, null, null, null, isBoundary, isOutletBoundary, outletFloor);

            var filled = new Meter[n];
            var visited = new bool[n];
            var popOrder = new int[n];
            var heapIdx = new int[n + 4];
            var heapKey = new Meter[n + 4];
            var heapTie = new long[n + 4];
            int worldGx0 = (int)(originX / dx).FloorToInt();
            int worldGz0 = (int)(originZ / dx).FloorToInt();

            var qsInM3PerYr = new Fraction[n];
            var mfdWeights = new Fraction[n * 8];
            var bestRec = new int[n];
            var bestRecDist = new Meter[n];
            var slopeMax = new Fraction[n];
            var shieldsGate = new Fraction[n];
            var incise = new Meter[n];

            var dist8 = new Meter[8];
            for (int d = 0; d < 8; d++)
                dist8[d] = dx * MfdChannelDistWeights[d];

            WorldYears legacyDtHill = dtYears / Fraction.Of(LegacyHillSubstepsPerSpaceStep);
            AreaM2 hillDiffArea = HillslopeDiffusivityM2PerYr * legacyDtHill;
            Fraction legacyHillDiffRatioBase = hillDiffArea / cellArea;
            Fraction legacyMaxHillRatio = Fraction.Of(0.18);
            Fraction minSlopeGate = Fraction.Of(1e-6);
            DischargeM3PerSec minQGate = DischargeM3PerSec.M3PerSec(Fraction.Of(1e-6));
            Meter coverCapH = Meter.Create(2.0);
            Fraction shieldsRampTop = CriticalShieldsTauStarFrac * Fraction.Of(1.45);
            Fraction manningNF = ManningN.N();
            Fraction cellAreaF = cellArea.SquareMeters();

            // 3. Coupled 10,000-yr Holocene SPACE two-layer erosion + 2 m hillslope weathering & Roering creep.
            if (!isTrueRockies)
            {
                for (int i = 0; i < n; i++)
                    incise[i] = Meter.Max(Meter.Zero, zPostMacro![i] - zSurf[i]);
            }

            for (int step = 0; step < ErosionSteps; step++)
            {
                if (isTrueRockies)
                {
                    if ((step % DryHillSubstepsPerWeatheringStep) == 0)
                    {
                        ApplyHeimsathDifferentialWeatheringStep(
                            n, zBedrock, hReg, zSurf, weathRateMeters, bulkRetention, isOutletBoundary, shieldsGate, incise);
                    }
                    for (int hs = 0; hs < HillSubstepsPerSpaceStep; hs++)
                    {
                        RunRoeringHillslopeCreepSubstep(
                            gridW, gridH, dx, hillsideMaxAngleDelta, maxHillRatio, maxSlopeRatioSq,
                            hillFluxCapFrac, slumpCapFrac, hillDiffRatioCell, zBedrock, hReg, zSurf, dRegAccum, isOutletBoundary, shieldsGate, incise);
                    }
                }

                // Wet bank-failure relaxation strictly localized to fluvially incised cutbanks (incise > 0):
                // zero effect on un-incised hillslopes (preserving 100% wet<->dry hillside symmetry).
                bool anyIncised = false;
                for (int i = 0; i < n; i++)
                {
                    if (incise[i] > Meter.Zero)
                    {
                        anyIncised = true;
                        break;
                    }
                }
                if (anyIncised)
                {
                    for (int hs = 0; hs < LegacyHillSubstepsPerSpaceStep; hs++)
                    {
                        Array.Clear(dRegAccum, 0, n);
                        for (int gz = 1; gz < gridH - 1; gz++)
                        {
                            int row = gz * gridW;
                            for (int gx = 0; gx < gridW - 1; gx++)
                                AccumulateHillslopeEdge(row + gx, row + gx + 1, dx, maxAngleDelta, legacyHillDiffRatioBase, legacyMaxHillRatio, maxSlopeRatioSq, hillFluxCapFrac, slumpCapFrac, incise, zSurf, hReg, isBoundary, dRegAccum);
                        }
                        for (int gz = 0; gz < gridH - 1; gz++)
                        {
                            int row = gz * gridW;
                            int nextRow = row + gridW;
                            for (int gx = 1; gx < gridW - 1; gx++)
                                AccumulateHillslopeEdge(row + gx, nextRow + gx, dx, maxAngleDelta, legacyHillDiffRatioBase, legacyMaxHillRatio, maxSlopeRatioSq, hillFluxCapFrac, slumpCapFrac, incise, zSurf, hReg, isBoundary, dRegAccum);
                        }
                        for (int i = 0; i < n; i++)
                        {
                            if (isBoundary[i] || dRegAccum[i] == Fraction.Zero) continue;
                            Fraction nextH = Fraction.Max(Fraction.Zero, hReg[i].Meters() + dRegAccum[i]);
                            Meter maxReg = Meter.Max(Meter.Zero, zPostMacro![i] - zBedrock[i]);
                            hReg[i] = Meter.Min(Meter.Meters(nextH), maxReg);
                            zSurf[i] = zBedrock[i] + hReg[i];
                        }
                    }
                }

                RunPriorityFlood(gridW, gridH, worldGx0, worldGz0, zSurf, isOutletBoundary, outletFloor, filled, visited, popOrder, heapIdx, heapKey, heapTie, out int popCount);

                for (int i = 0; i < n; i++)
                    dischargeQ[i] = localQ![i] + inflowQ[i];
                Array.Clear(qsInM3PerYr, 0, n);

                for (int k = popCount - 1; k >= 0; k--)
                {
                    int i = popOrder[k];
                    if (isOutletBoundary[i])
                    {
                        bestRec[i] = -1;
                        slopeMax[i] = Fraction.Zero;
                        continue;
                    }

                    int cx = i % gridW;
                    int cz = i / gridW;
                    Meter zc = filled[i];
                    DischargeM3PerSec qLocal = dischargeQ[i];
                    bool isChannelFlow = qLocal > MfdChannelQGate;

                    Fraction bestS = Fraction.Zero;
                    int bRec = -1;
                    Meter bDist = dx;
                    Fraction wSum = Fraction.Zero;
                    int baseW = i * 8;

                    for (int d = 0; d < 8; d++)
                    {
                        int nx = cx + Dx8[d];
                        int nz = cz + Dz8[d];
                        if ((uint)nx >= (uint)gridW || (uint)nz >= (uint)gridH)
                        {
                            mfdWeights[baseW + d] = Fraction.Zero;
                            continue;
                        }
                        int nb = nz * gridW + nx;
                        Meter drop = zc - filled[nb];
                        if (drop <= Meter.Zero)
                        {
                            mfdWeights[baseW + d] = Fraction.Zero;
                            continue;
                        }
                        Fraction s = drop / dist8[d];
                        if (s > bestS)
                        {
                            bestS = s;
                            bRec = nb;
                            bDist = dist8[d];
                        }
                        Fraction s2 = s * s;
                        Fraction sPow = isChannelFlow ? (s2 * s2) : (s * s.Sqrt());
                        Fraction w = sPow * MfdDirFactors[d];
                        mfdWeights[baseW + d] = w;
                        wSum = wSum + w;
                    }

                    bestRec[i] = bRec;
                    bestRecDist[i] = bDist;
                    slopeMax[i] = bestS;

                    if (wSum > Fraction.Zero)
                    {
                        for (int d = 0; d < 8; d++)
                        {
                            Fraction w = mfdWeights[baseW + d] / wSum;
                            mfdWeights[baseW + d] = w;
                            if (w > Fraction.Zero)
                            {
                                int nb = (cz + Dz8[d]) * gridW + (cx + Dx8[d]);
                                dischargeQ[nb] += qLocal * w;
                            }
                        }
                    }
                }

                for (int k = popCount - 1; k >= 0; k--)
                {
                    int i = popOrder[k];
                    if (isOutletBoundary[i]) continue;

                    DischargeM3PerSec q = dischargeQ[i];
                    Fraction s = slopeMax[i];
                    int rec = bestRec[i];
                    if (rec < 0 || s <= minSlopeGate || q <= minQGate)
                    {
                        shieldsGate[i] = Fraction.Zero;
                        continue;
                    }

                    AreaM2 effArea = q / RefRunoffScaleMps;
                    Meter width = Meter.Max(dx, Meter.Meters(HeyThorneWidthCoeff * (q.CubicMetersPerSec().Sqrt())));
                    Fraction unitQ = q.CubicMetersPerSec() / width.Meters();

                    Fraction cover = hReg[i] > coverCapH
                        ? Fraction.One
                        : Fraction.One - (-(hReg[i] / AlluvialShieldScaleHStarMeters)).Exp();
                    Fraction expose = Fraction.One - cover;
                    Meter effD50 = Meter.Meters(M0_0021.Meters() * cover + d50[i].Meters() * expose);

                    Fraction nUq = manningNF * unitQ;
                    Meter hw = Meter.Meters((nUq / s.Sqrt()).Pow(F0_6));
                    Fraction tauB = RhoWaterKgPerM3.KgPerM3() * GravityMps2Frac * hw.Meters() * s;
                    Fraction tauStar = tauB / (SubmergedRhoGFrac * effD50.Meters());

                    Fraction qOut;
                    AreaM2 depRefArea = AreaM2.Max(cellArea, effArea);
                    Fraction gFactor = SedimentDepositionRatioGFrac * (cellArea / depRefArea);
                    if (tauStar <= CriticalShieldsTauStarFrac)
                    {
                        shieldsGate[i] = Fraction.Zero;
                        qOut = qsInM3PerYr[i];
                        if (qOut <= F1e_6) continue;
                        qOut = qOut / (Fraction.One + gFactor);
                    }
                    else
                    {
                        Fraction gate = ModelMath.SmoothStep(CriticalShieldsTauStarFrac, shieldsRampTop, tauStar);
                        shieldsGate[i] = gate;

                        Fraction sqrtEffArea = effArea.SqrtMeters().Meters();
                        Fraction eSoilPerYr = SoilErodibilityKPerYear.PerYear() * cover * gate * sqrtEffArea * s;
                        Fraction eRockPerYr = kRock![i].PerYear() * expose * gate * sqrtEffArea * s;

                        Fraction eFlux = (eSoilPerYr + BedrockRetainedFrac * eRockPerYr) * cellAreaF;
                        qOut = (qsInM3PerYr[i] + eFlux) / (Fraction.One + gFactor);
                    }

                    int cx = i % gridW;
                    int cz = i / gridW;
                    int baseW = i * 8;
                    for (int d = 0; d < 8; d++)
                    {
                        Fraction w = mfdWeights[baseW + d];
                        if (w > Fraction.Zero)
                        {
                            int nb = (cz + Dz8[d]) * gridW + (cx + Dx8[d]);
                            qsInM3PerYr[nb] += qOut * w;
                        }
                    }
                }

                for (int k = 0; k < popCount; k++)
                {
                    int i = popOrder[k];
                    if (isBoundary[i]) continue;
                    int rec = bestRec[i];
                    if (rec < 0) continue;

                    Fraction gate = shieldsGate[i];
                    Fraction qIn = qsInM3PerYr[i];
                    if (gate <= Fraction.Zero && qIn <= F1e_6) continue;

                    DischargeM3PerSec q = dischargeQ[i];
                    AreaM2 effArea = q / RefRunoffScaleMps;
                    Meter zRec = zSurf[rec];
                    AreaM2 depRefArea = AreaM2.Max(cellArea, effArea);
                    Fraction gFactor = SedimentDepositionRatioGFrac * (cellArea / depRefArea);
                    Fraction invOnePlusG = Fraction.One / (Fraction.One + gFactor);
                    Fraction dInMeters = (SedimentDepositionRatioGFrac / depRefArea.SquareMeters()) * (qIn * invOnePlusG) * dtYears.Years();

                    Fraction alpha = Fraction.Zero;
                    if (gate > Fraction.Zero)
                    {
                        Fraction cover = hReg[i] > coverCapH
                            ? Fraction.One
                            : Fraction.One - (-(hReg[i] / AlluvialShieldScaleHStarMeters)).Exp();
                        Fraction expose = Fraction.One - cover;
                        ErodibilityPerYear kEff = ErodibilityPerYear.PerYear(
                            (SoilErodibilityKPerYear.PerYear() * cover + kRock![i].PerYear() * expose) * gate * invOnePlusG);
                        alpha = (kEff * dtYears) * (effArea.SqrtMeters() / bestRecDist[i]);
                    }
                    Meter zTarget = Meter.Meters((zSurf[i].Meters() + dInMeters + alpha * zRec.Meters()) / (Fraction.One + alpha));

                    Meter zOld = zSurf[i];
                    if (zTarget < zOld)
                    {
                        Meter cut = zOld - zTarget;
                        Meter soilCut = Meter.Min(hReg[i], cut);
                        hReg[i] -= soilCut;
                        Fraction remFrac = cut.Meters() > F1e_12 ? (cut - soilCut) / cut : Fraction.Zero;
                        if (remFrac > Fraction.Zero)
                        {
                            Fraction alphaRock = (kRock![i] * (dtYears * remFrac)) * gate * (effArea.SqrtMeters() / bestRecDist[i]);
                            Meter zBedTarget = Meter.Meters((zBedrock[i].Meters() + alphaRock * zRec.Meters()) / (Fraction.One + alphaRock));
                            Meter rockCut = Meter.Max(Meter.Zero, zBedrock[i] - zBedTarget);
                            zBedrock[i] -= rockCut;
                        }
                        zSurf[i] = zBedrock[i] + hReg[i];
                        if (isTrueRockies)
                            incise[i] += cut;
                        else
                            incise[i] = Meter.Max(incise[i], Meter.Max(Meter.Zero, zPostMacro![i] - zSurf[i]));
                    }
                    else if (zTarget > zOld)
                    {
                        Meter maxAllowedSurf = Meter.Min(zPostMacro![i], Meter.Max(zOld, filled[i] - PriorityFloodEpsMeters));
                        Meter zClamped = Meter.Min(zTarget, maxAllowedSurf);
                        Meter fill = Meter.Max(Meter.Zero, zClamped - zOld);
                        if (fill > Meter.Zero)
                        {
                            hReg[i] += fill;
                            zSurf[i] = zBedrock[i] + hReg[i];
                        }
                    }
                }
            }

            // 4. Pack stored 44 x 44 equilibrated surface & geology arrays.
            return PackStoredTile(
                coreMinX, coreMinZ, originX, originZ, maxX, maxZ, dx, gridW, storeStart,
                zSurf, hReg, zBedrock, d50, bedrockErodFactor, fractureWeakness,
                carveSig, carveRev);
        }

        private static LocalErosionTile PackStoredTile(
            Meter coreMinX, Meter coreMinZ,
            Meter originX, Meter originZ, Meter maxX, Meter maxZ,
            Meter dx, int gridW, int storeStart,
            Meter[] zSurf, Meter[] hReg, Meter[] zBedrock,
            Meter[] d50, Fraction[] bedrockErodFactor, Fraction[] fractureWeakness,
            Meter[] carveSig, int carveRev)
        {
            const int sCount = StoreSide * StoreSide;
            var outSurf = new Meter[sCount];
            var outReg = new Meter[sCount];
            var outBed = new Meter[sCount];
            var outD50 = new Meter[sCount];
            var outErod = new Fraction[sCount];
            var outFracW = new Fraction[sCount];

            for (int sz = 0; sz < StoreSide; sz++)
            {
                int gz = storeStart + sz;
                int srcRow = gz * gridW;
                int dstRow = sz * StoreSide;
                for (int sx = 0; sx < StoreSide; sx++)
                {
                    int src = srcRow + storeStart + sx;
                    int dst = dstRow + sx;
                    outSurf[dst] = zSurf[src];
                    outReg[dst] = hReg[src];
                    outBed[dst] = zBedrock[src];
                    outD50[dst] = d50[src];
                    outErod[dst] = bedrockErodFactor[src];
                    outFracW[dst] = fractureWeakness[src];
                }
            }

            Meter storeOriginX = coreMinX - dx * Fraction.Of(StorePadCells);
            Meter storeOriginZ = coreMinZ - dx * Fraction.Of(StorePadCells);
            return new LocalErosionTile(
                storeOriginX, storeOriginZ, dx, StoreSide,
                outSurf, outReg, outBed, outD50, outErod, outFracW,
                originX, originZ, maxX, maxZ, carveSig, carveRev);
        }

        private static void ApplyHeimsathDifferentialWeatheringStep(
            int n,
            Meter[] zBedrock,
            Meter[] hReg,
            Meter[] zSurf,
            Meter[] weathRateMeters,
            Fraction[] bulkRetention,
            bool[]? pinnedBoundary,
            Fraction[]? activeFluvialShieldsGate,
            Meter[]? fluvialIncise)
        {
            Fraction invHStar = Fraction.One / SoilProdDepthScaleHStarMeters.Meters();
            for (int i = 0; i < n; i++)
            {
                if (weathRateMeters[i] <= Meter.Zero)
                    continue;
                if (pinnedBoundary != null && pinnedBoundary[i])
                    continue;
                if (activeFluvialShieldsGate != null && activeFluvialShieldsGate[i] > Fraction.Zero)
                    continue;
                if (fluvialIncise != null && fluvialIncise[i] > Meter.Zero)
                    continue;
                Fraction expShield = (-(hReg[i].Meters() * invHStar)).Exp();
                Meter dBed = Meter.Min(
                    MaxWeatheringBedCutPerStepMeters,
                    Meter.Meters(weathRateMeters[i].Meters() * expShield));
                if (dBed <= Meter.Zero)
                    continue;
                Meter prevBed = zBedrock[i];
                Meter nextBed = Meter.Max(MinBedrockElevMeters, prevBed - dBed);
                Meter actualCut = prevBed - nextBed;
                if (actualCut <= Meter.Zero)
                    continue;
                zBedrock[i] = nextBed;
                hReg[i] += Meter.Meters(actualCut.Meters() * bulkRetention[i]);
                zSurf[i] = nextBed + hReg[i];
            }
        }

        private static void RunRoeringHillslopeCreepSubstep(
            int gridW,
            int gridH,
            Meter dx,
            Meter maxAngleDelta,
            Fraction maxHillRatio,
            Fraction maxSlopeRatioSq,
            Fraction hillFluxCapFrac,
            Fraction slumpCapFrac,
            Fraction[] hillDiffRatioCell,
            Meter[] zBedrock,
            Meter[] hReg,
            Meter[] zSurf,
            Fraction[] dRegAccum,
            bool[]? pinnedBoundary,
            Fraction[]? activeFluvialShieldsGate,
            Meter[]? fluvialIncise)
        {
            int n = gridW * gridH;
            Array.Clear(dRegAccum, 0, n);
            Fraction invDx = Fraction.One / dx.Meters();
            Fraction invScSq = Fraction.One / HillsideCriticalSlopeScSqFrac;
            Fraction maxAngleM = maxAngleDelta.Meters();

            // Horizontal edges (skipping outer top/bottom border rows and incised/active fluvial channel edges).
            for (int gz = 1; gz < gridH - 1; gz++)
            {
                int row = gz * gridW;
                int rowEnd = row + gridW - 1;
                for (int lIdx = row; lIdx < rowEnd; lIdx++)
                {
                    int rIdx = lIdx + 1;
                    if (activeFluvialShieldsGate != null
                        && (activeFluvialShieldsGate[lIdx] > Fraction.Zero || activeFluvialShieldsGate[rIdx] > Fraction.Zero))
                        continue;
                    if (fluvialIncise != null
                        && (fluvialIncise[lIdx] > Meter.Zero || fluvialIncise[rIdx] > Meter.Zero))
                        continue;
                    Fraction dzM = zSurf[lIdx].Meters() - zSurf[rIdx].Meters();
                    if (dzM == Fraction.Zero)
                        continue;

                    bool leftDonor = dzM > Fraction.Zero;
                    Fraction donorH = leftDonor ? hReg[lIdx].Meters() : hReg[rIdx].Meters();
                    if (donorH <= Fraction.Zero)
                        continue;

                    Fraction edgeRatioBase = (hillDiffRatioCell[lIdx] + hillDiffRatioCell[rIdx]) * F0_5;
                    if (edgeRatioBase <= Fraction.Zero)
                        continue;
                    Fraction slopeF = dzM * invDx;
                    Fraction sRatioSq = Fraction.Min(maxSlopeRatioSq, (slopeF * slopeF) * invScSq);
                    Fraction rDiff = Fraction.Min(maxHillRatio, edgeRatioBase / (Fraction.One - sRatioSq));
                    Fraction flux = rDiff * dzM;

                    if (leftDonor)
                    {
                        flux = Fraction.Min(flux, donorH * hillFluxCapFrac);
                        if (dzM > maxAngleM)
                            flux = Fraction.Max(flux, Fraction.Min(donorH * slumpCapFrac, (dzM - maxAngleM) * slumpCapFrac));
                    }
                    else
                    {
                        flux = -Fraction.Min(-flux, donorH * hillFluxCapFrac);
                        Fraction negDz = -dzM;
                        if (negDz > maxAngleM)
                            flux = Fraction.Min(flux, -Fraction.Min(donorH * slumpCapFrac, (negDz - maxAngleM) * slumpCapFrac));
                    }

                    dRegAccum[lIdx] -= flux;
                    dRegAccum[rIdx] += flux;
                }
            }

            // Vertical edges (skipping outer left/right border columns and incised/active fluvial channel edges).
            for (int gz = 0; gz < gridH - 1; gz++)
            {
                int row = gz * gridW;
                int nextRow = row + gridW;
                for (int gx = 1; gx < gridW - 1; gx++)
                {
                    int lIdx = row + gx;
                    int rIdx = nextRow + gx;
                    if (activeFluvialShieldsGate != null
                        && (activeFluvialShieldsGate[lIdx] > Fraction.Zero || activeFluvialShieldsGate[rIdx] > Fraction.Zero))
                        continue;
                    if (fluvialIncise != null
                        && (fluvialIncise[lIdx] > Meter.Zero || fluvialIncise[rIdx] > Meter.Zero))
                        continue;
                    Fraction dzM = zSurf[lIdx].Meters() - zSurf[rIdx].Meters();
                    if (dzM == Fraction.Zero)
                        continue;

                    bool leftDonor = dzM > Fraction.Zero;
                    Fraction donorH = leftDonor ? hReg[lIdx].Meters() : hReg[rIdx].Meters();
                    if (donorH <= Fraction.Zero)
                        continue;

                    Fraction edgeRatioBase = (hillDiffRatioCell[lIdx] + hillDiffRatioCell[rIdx]) * F0_5;
                    if (edgeRatioBase <= Fraction.Zero)
                        continue;
                    Fraction slopeF = dzM * invDx;
                    Fraction sRatioSq = Fraction.Min(maxSlopeRatioSq, (slopeF * slopeF) * invScSq);
                    Fraction rDiff = Fraction.Min(maxHillRatio, edgeRatioBase / (Fraction.One - sRatioSq));
                    Fraction flux = rDiff * dzM;

                    if (leftDonor)
                    {
                        flux = Fraction.Min(flux, donorH * hillFluxCapFrac);
                        if (dzM > maxAngleM)
                            flux = Fraction.Max(flux, Fraction.Min(donorH * slumpCapFrac, (dzM - maxAngleM) * slumpCapFrac));
                    }
                    else
                    {
                        flux = -Fraction.Min(-flux, donorH * hillFluxCapFrac);
                        Fraction negDz = -dzM;
                        if (negDz > maxAngleM)
                            flux = Fraction.Min(flux, -Fraction.Min(donorH * slumpCapFrac, (negDz - maxAngleM) * slumpCapFrac));
                    }

                    dRegAccum[lIdx] -= flux;
                    dRegAccum[rIdx] += flux;
                }
            }

            // Update interior cells (zero artificial zPostMacro cap — mobile colluvium & talus conserve mass!).
            for (int gz = 1; gz < gridH - 1; gz++)
            {
                int row = gz * gridW;
                for (int gx = 1; gx < gridW - 1; gx++)
                {
                    int i = row + gx;
                    Fraction prevH = hReg[i].Meters();
                    Fraction nextH = Fraction.Max(Fraction.Zero, prevH + dRegAccum[i]);
                    dRegAccum[i] = nextH - prevH;
                    hReg[i] = Meter.Meters(nextH);
                    zSurf[i] = zBedrock[i] + hReg[i];
                }
            }

            // Constant-gradient Neumann apron border update: border cells follow their inward neighbor's
            // net regolith delta so no Dirichlet hinge/step forms at the outer apron ring (keeping wet outlet sills pinned).
            int lastCol = gridW - 1;
            int lastRow = (gridH - 1) * gridW;
            int prevLastRow = (gridH - 2) * gridW;

            for (int gx = 1; gx < lastCol; gx++)
            {
                ApplyNeumannBorderDelta(gx, gridW + gx, zBedrock, hReg, zSurf, dRegAccum, pinnedBoundary);
                ApplyNeumannBorderDelta(lastRow + gx, prevLastRow + gx, zBedrock, hReg, zSurf, dRegAccum, pinnedBoundary);
            }
            for (int gz = 1; gz < gridH - 1; gz++)
            {
                int row = gz * gridW;
                ApplyNeumannBorderDelta(row, row + 1, zBedrock, hReg, zSurf, dRegAccum, pinnedBoundary);
                ApplyNeumannBorderDelta(row + lastCol, row + lastCol - 1, zBedrock, hReg, zSurf, dRegAccum, pinnedBoundary);
            }

            // 4 corners copy diagonal interior neighbor's delta.
            ApplyNeumannBorderDelta(0, gridW + 1, zBedrock, hReg, zSurf, dRegAccum, pinnedBoundary);
            ApplyNeumannBorderDelta(lastCol, gridW + lastCol - 1, zBedrock, hReg, zSurf, dRegAccum, pinnedBoundary);
            ApplyNeumannBorderDelta(lastRow, prevLastRow + 1, zBedrock, hReg, zSurf, dRegAccum, pinnedBoundary);
            ApplyNeumannBorderDelta(lastRow + lastCol, prevLastRow + lastCol - 1, zBedrock, hReg, zSurf, dRegAccum, pinnedBoundary);
        }

        private static void ApplyNeumannBorderDelta(
            int borderIdx,
            int innerIdx,
            Meter[] zBedrock,
            Meter[] hReg,
            Meter[] zSurf,
            Fraction[] appliedDelta,
            bool[]? pinnedBoundary)
        {
            if (pinnedBoundary != null && pinnedBoundary[borderIdx])
                return;
            Fraction nextH = Fraction.Max(Fraction.Zero, hReg[borderIdx].Meters() + appliedDelta[innerIdx]);
            hReg[borderIdx] = Meter.Meters(nextH);
            zSurf[borderIdx] = zBedrock[borderIdx] + hReg[borderIdx];
        }

        private static void AccumulateHillslopeEdge(
            int lIdx, int rIdx,
            Meter dx, Meter maxAngleDelta,
            Fraction hillDiffRatioBase, Fraction maxHillRatio, Fraction maxSlopeRatioSq,
            Fraction hillFluxCapFrac, Fraction slumpCapFrac,
            Meter[] incise, Meter[] zSurf, Meter[] hReg, bool[] isBoundary, Fraction[] dRegAccum)
        {
            Meter maxIncise = Meter.Max(incise[lIdx], incise[rIdx]);
            if (maxIncise <= Meter.Zero) return;

            Fraction inciseGate = ModelMath.SmoothStep(Meter.Zero, M0_25, maxIncise);
            Meter dz = zSurf[lIdx] - zSurf[rIdx];
            Fraction slopeF = dz / dx;
            Fraction sRatioSq = Fraction.Min(maxSlopeRatioSq, (slopeF * slopeF) / CriticalSlopeScSqFrac);
            Fraction rDiff = Fraction.Min(maxHillRatio, hillDiffRatioBase / (Fraction.One - sRatioSq)) * inciseGate;
            Fraction flux = rDiff * dz.Meters();
            if (flux > Fraction.Zero) flux = Fraction.Min(flux, hReg[lIdx].Meters() * hillFluxCapFrac);
            else if (flux < Fraction.Zero) flux = -Fraction.Min(-flux, hReg[rIdx].Meters() * hillFluxCapFrac);

            if (dz > maxAngleDelta && hReg[lIdx] > Meter.Zero)
                flux = Fraction.Max(flux, Fraction.Min(hReg[lIdx].Meters() * slumpCapFrac, (dz - maxAngleDelta).Meters() * slumpCapFrac) * inciseGate);
            else if (-dz > maxAngleDelta && hReg[rIdx] > Meter.Zero)
                flux = Fraction.Min(flux, -Fraction.Min(hReg[rIdx].Meters() * slumpCapFrac, (-dz - maxAngleDelta).Meters() * slumpCapFrac) * inciseGate);

            if (!isBoundary[lIdx]) dRegAccum[lIdx] -= flux;
            if (!isBoundary[rIdx]) dRegAccum[rIdx] += flux;
        }

        public Meter SampleSurfaceOnly(Meter xMeters, Meter zMeters)
        {
            if (_dryTerrain != null)
                return SamplePostMacroMeters(_dryTerrain, xMeters, zMeters);
            GetGodotAlignedTriangle(xMeters, zMeters, _originX, _originZ, _dx, _side, _zSurf,
                out int ia, out int ib, out int ic, out Fraction ba, out Fraction bb, out Fraction bc,
                out _, out _, out _, out _, out _, out _);
            return Meter.Max(MinElevMeters, Meter.Meters(_zSurf[ia].Meters() * ba + _zSurf[ib].Meters() * bb + _zSurf[ic].Meters() * bc));
        }

        public void SampleGeology(
            Meter xMeters, Meter zMeters,
            out Meter regolithThicknessMeters, out Meter bedrockElevMeters,
            out Meter d50Meters, out Fraction erodFrac, out Fraction fracWeakFrac)
        {
            if (_dryTerrain != null)
            {
                Meter surf = SamplePostMacroMeters(_dryTerrain, xMeters, zMeters);
                RockiesGeologySample gs = _dryTerrain.Geology.SampleAt(xMeters, zMeters);
                regolithThicknessMeters = gs.RegolithSoilThicknessMeters;
                bedrockElevMeters = Meter.Max(MinBedrockElevMeters, surf - regolithThicknessMeters);
                d50Meters = gs.BaseGrainD50Meters;
                erodFrac = Fraction.Of(gs.BedrockErodibilityFactor);
                fracWeakFrac = gs.FractureWeaknessFrac;
                return;
            }

            GetGodotAlignedTriangle(xMeters, zMeters, _originX, _originZ, _dx, _side, _zSurf,
                out int ia, out int ib, out int ic, out Fraction ba, out Fraction bb, out Fraction bc,
                out _, out _, out _, out _, out _, out _);
            regolithThicknessMeters = Meter.Max(Meter.Zero, Meter.Meters(_hReg[ia].Meters() * ba + _hReg[ib].Meters() * bb + _hReg[ic].Meters() * bc));
            bedrockElevMeters = Meter.Max(MinBedrockElevMeters, Meter.Meters(_zBedrock[ia].Meters() * ba + _zBedrock[ib].Meters() * bb + _zBedrock[ic].Meters() * bc));
            d50Meters = Meter.Max(MinD50Meters, Meter.Meters(_d50[ia].Meters() * ba + _d50[ib].Meters() * bb + _d50[ic].Meters() * bc));
            erodFrac = Fraction.Max(Fraction.Zero, _erod[ia] * ba + _erod[ib] * bb + _erod[ic] * bc);
            fracWeakFrac = (_fracW[ia] * ba + _fracW[ib] * bb + _fracW[ic] * bc).Limit01();
        }
    }

    /// <summary>Stage 2 (2 m): Macro-aligned sparse-corridor D8 thalweg trace, hydraulics, and spatially bucketed StreamReachSegments.</summary>
    private sealed class MacroFlowTile
    {
        public readonly bool IsDry;
        private readonly Meter _originX;
        private readonly Meter _originZ;
        private readonly Meter _dx;
        private readonly int _gridW;
        private readonly int[] _cellToCorr;
        private readonly Meter[] _zSurf;
        private readonly DischargeM3PerSec[] _q;
        private readonly Meter[] _waterY;
        private readonly Meter[] _depth;
        private readonly Meter[] _halfW;
        private readonly Fraction[] _dirX;
        private readonly Fraction[] _dirZ;
        private readonly Fraction[] _wet;
        private readonly Meter[] _carve;
        private readonly Meter[] _distW;
        private readonly SpeedMps[] _speed;
        private readonly ChannelSlope[] _slope;
        private readonly FroudeNumber[] _froude;
        private readonly byte[] _isThalweg;
        private readonly byte[] _isLocalTarn;
        private readonly Dictionary<(int Tx, int Tz), StreamReachSegment[]> _buckets;
        private readonly Meter _sigMinX;
        private readonly Meter _sigMinZ;
        private readonly Meter _sigMaxX;
        private readonly Meter _sigMaxZ;
        private readonly Meter[] _carveSig;
        public int BuiltCarveRev;
        public long LastAccessTick;

        private MacroFlowTile(Meter minX, Meter minZ, Meter maxX, Meter maxZ, Meter[] carveSig, int carveRev)
        {
            IsDry = true;
            _cellToCorr = Array.Empty<int>();
            _zSurf = Array.Empty<Meter>();
            _q = Array.Empty<DischargeM3PerSec>();
            _waterY = Array.Empty<Meter>();
            _depth = Array.Empty<Meter>();
            _halfW = Array.Empty<Meter>();
            _dirX = Array.Empty<Fraction>();
            _dirZ = Array.Empty<Fraction>();
            _wet = Array.Empty<Fraction>();
            _carve = Array.Empty<Meter>();
            _distW = Array.Empty<Meter>();
            _speed = Array.Empty<SpeedMps>();
            _slope = Array.Empty<ChannelSlope>();
            _froude = Array.Empty<FroudeNumber>();
            _isThalweg = Array.Empty<byte>();
            _isLocalTarn = Array.Empty<byte>();
            _buckets = new Dictionary<(int Tx, int Tz), StreamReachSegment[]>();
            _sigMinX = minX; _sigMinZ = minZ; _sigMaxX = maxX; _sigMaxZ = maxZ;
            _carveSig = carveSig; BuiltCarveRev = carveRev;
        }

        private MacroFlowTile(
            Meter originX, Meter originZ, Meter dx, int gridW,
            int[] cellToCorr,
            Meter[] zSurf, DischargeM3PerSec[] q, Meter[] waterY, Meter[] depth,
            Meter[] halfW, Fraction[] dirX, Fraction[] dirZ, Fraction[] wet, Meter[] carve, Meter[] distW,
            SpeedMps[] speed, ChannelSlope[] slope, FroudeNumber[] froude,
            byte[] isThalweg, byte[] isLocalTarn, Dictionary<(int Tx, int Tz), StreamReachSegment[]> buckets,
            Meter minX, Meter minZ, Meter maxX, Meter maxZ, Meter[] carveSig, int carveRev)
        {
            IsDry = false;
            _originX = originX; _originZ = originZ; _dx = dx; _gridW = gridW;
            _cellToCorr = cellToCorr;
            _zSurf = zSurf; _q = q; _waterY = waterY; _depth = depth;
            _halfW = halfW; _dirX = dirX; _dirZ = dirZ; _wet = wet; _carve = carve; _distW = distW;
            _speed = speed; _slope = slope; _froude = froude;
            _isThalweg = isThalweg; _isLocalTarn = isLocalTarn; _buckets = buckets;
            _sigMinX = minX; _sigMinZ = minZ; _sigMaxX = maxX; _sigMaxZ = maxZ;
            _carveSig = carveSig; BuiltCarveRev = carveRev;
        }

        public StreamReachSegment[] GetBucketSegments(int tx, int tz)
            => _buckets.TryGetValue((tx, tz), out StreamReachSegment[]? segs) ? segs : Array.Empty<StreamReachSegment>();

        public bool CarveSigMatches(TerrainField terrain)
            => LocalFluvialErosionField.CarveSigMatches(terrain, _sigMinX, _sigMinZ, _sigMaxX, _sigMaxZ, _carveSig);

        private static bool IsCoordInCore(Meter x, Meter z, Meter coreMinX, Meter coreMinZ, Meter coreMaxX, Meter coreMaxZ)
            => x >= coreMinX && x < coreMaxX && z >= coreMinZ && z < coreMaxZ;

        private static bool IsNodeInteriorMergeable(
            int c, bool[] isThalweg, int[] thalwegInCount,
            Meter[] smoothX, Meter[] smoothZ,
            Meter coreMinX, Meter coreMinZ, Meter coreMaxX, Meter coreMaxZ)
        {
            if (!isThalweg[c] || thalwegInCount[c] != 1) return false;
            Meter x = smoothX[c], z = smoothZ[c];
            return x >= coreMinX + M8_0 && x <= coreMaxX - M8_0 && z >= coreMinZ + M8_0 && z <= coreMaxZ - M8_0;
        }

        private static int FindLowestCorridorCellInMesoCell(
            int mgx, int mgz,
            Meter mesoMinX, Meter mesoMinZ, Meter mesoCell,
            Meter originX, Meter originZ, Meter dx, int gridW,
            int[] cellToCorr, Meter[] zSurf)
        {
            Meter cellCenterX = mesoMinX + mesoCell * (Fraction.Of(mgx) + F0_5);
            Meter cellCenterZ = mesoMinZ + mesoCell * (Fraction.Of(mgz) + F0_5);
            Meter halfMeso = mesoCell * F0_5;
            int lMinX = Math.Max(1, ((cellCenterX - halfMeso - originX) / dx).FloorToInt());
            int lMaxX = Math.Min(gridW - 2, ((cellCenterX + halfMeso - originX) / dx).CeilingToInt());
            int lMinZ = Math.Max(1, ((cellCenterZ - halfMeso - originZ) / dx).FloorToInt());
            int lMaxZ = Math.Min(gridW - 2, ((cellCenterZ + halfMeso - originZ) / dx).CeilingToInt());
            int bestC = -1;
            Meter bestZ = Meter.Create(1e12);
            for (int lz = lMinZ; lz <= lMaxZ; lz++)
            {
                int lRow = lz * gridW;
                for (int lx = lMinX; lx <= lMaxX; lx++)
                {
                    int c = cellToCorr[lRow + lx];
                    if (c >= 0 && zSurf[c] < bestZ) { bestZ = zSurf[c]; bestC = c; }
                }
            }
            return bestC;
        }

        private static int FindLowestEdgeCorridorCellInMesoCell(
            int mgx, int mgz, int rgx, int rgz,
            Meter mesoMinX, Meter mesoMinZ, Meter mesoCell,
            Meter originX, Meter originZ, Meter dx, int gridW,
            int[] cellToCorr, Meter[] zSurf)
        {
            int dirX = Math.Sign(rgx - mgx);
            int dirZ = Math.Sign(rgz - mgz);
            if (dirX == 0 && dirZ == 0)
                return FindLowestCorridorCellInMesoCell(rgx, rgz, mesoMinX, mesoMinZ, mesoCell, originX, originZ, dx, gridW, cellToCorr, zSurf);

            Meter cellCenterX = mesoMinX + mesoCell * (Fraction.Of(rgx) + F0_5);
            Meter cellCenterZ = mesoMinZ + mesoCell * (Fraction.Of(rgz) + F0_5);
            Meter halfMeso = mesoCell * F0_5;
            int lMinX = Math.Max(1, ((cellCenterX - halfMeso - originX) / dx).FloorToInt());
            int lMaxX = Math.Min(gridW - 2, ((cellCenterX + halfMeso - originX) / dx).CeilingToInt());
            int lMinZ = Math.Max(1, ((cellCenterZ - halfMeso - originZ) / dx).FloorToInt());
            int lMaxZ = Math.Min(gridW - 2, ((cellCenterZ + halfMeso - originZ) / dx).CeilingToInt());

            int edgeX = dirX > 0 ? lMinX : lMaxX;
            int edgeZ = dirZ > 0 ? lMinZ : lMaxZ;
            int bestC = -1;
            Meter bestZ = Meter.Create(1e12);

            for (int lz = lMinZ; lz <= lMaxZ; lz++)
            {
                int lRow = lz * gridW;
                for (int lx = lMinX; lx <= lMaxX; lx++)
                {
                    bool onSharedEdge = (dirX != 0 && lx == edgeX) || (dirZ != 0 && lz == edgeZ);
                    if (!onSharedEdge) continue;
                    int c = cellToCorr[lRow + lx];
                    if (c >= 0 && zSurf[c] < bestZ) { bestZ = zSurf[c]; bestC = c; }
                }
            }

            return bestC >= 0
                ? bestC
                : FindLowestCorridorCellInMesoCell(rgx, rgz, mesoMinX, mesoMinZ, mesoCell, originX, originZ, dx, gridW, cellToCorr, zSurf);
        }

        public static MacroFlowTile Build(LocalFluvialErosionField owner, TerrainField terrain, MesoDrainageTile meso, int mx, int mz, int carveRev)
        {
            Meter coreMinX = MesoCoreMinMeters(mx);
            Meter coreMinZ = MesoCoreMinMeters(mz);
            Meter coreMaxX = coreMinX + MacroTileSpanMeters;
            Meter coreMaxZ = coreMinZ + MacroTileSpanMeters;
            Meter dx = LocalCellSizeMeters;
            AreaM2 cellArea = AreaM2.FromRect(dx, dx);
            const int gridW = MacroFlowGridW;

            Meter originX = coreMinX - MacroFlowApronSpanMeters;
            Meter originZ = coreMinZ - MacroFlowApronSpanMeters;
            Meter maxX = originX + dx * Fraction.Of(gridW);
            Meter maxZ = originZ + dx * Fraction.Of(gridW);

            meso.ReadGrid(
                out Meter mesoMinX, out Meter mesoMinZ, out Meter mesoCell, out int mesoGw,
                out DischargeM3PerSec[] mesoQ, out int[] mesoRec, out bool[] mesoChannel,
                out bool[] mesoIsHead, out Meter[] mesoFilled, out Meter[] mesoChainDist);

            int mgMinX = Math.Max(0, ((originX - mesoMinX) / mesoCell).FloorToInt() - 2);
            int mgMaxX = Math.Min(mesoGw - 1, ((maxX - mesoMinX) / mesoCell).CeilingToInt() + 2);
            int mgMinZ = Math.Max(0, ((originZ - mesoMinZ) / mesoCell).FloorToInt() - 2);
            int mgMaxZ = Math.Min(mesoGw - 1, ((maxZ - mesoMinZ) / mesoCell).CeilingToInt() + 2);

            // 1. Build dilated ±32 m (5x5 Meso cell) corridor mask around every mesoChannel cell.
            var corrMeso = new bool[mesoGw * mesoGw];
            bool anyCorrMeso = false;
            for (int mgz = mgMinZ; mgz <= mgMaxZ; mgz++)
            {
                int row = mgz * mesoGw;
                for (int mgx = mgMinX; mgx <= mgMaxX; mgx++)
                {
                    if (!mesoChannel[row + mgx]) continue;
                    anyCorrMeso = true;
                    DischargeM3PerSec mqCell = mesoQ[row + mgx];
                    int padMeso = mqCell >= DischargeM3PerSec.M3PerSec(Fraction.Of(200.0))
                        ? 4
                        : (mqCell >= DischargeM3PerSec.M3PerSec(Fraction.Of(100.0)) ? 3 : 2);
                    int z0 = Math.Max(0, mgz - padMeso);
                    int z1 = Math.Min(mesoGw - 1, mgz + padMeso);
                    int x0 = Math.Max(0, mgx - padMeso);
                    int x1 = Math.Min(mesoGw - 1, mgx + padMeso);
                    for (int dz = z0; dz <= z1; dz++)
                    {
                        int dRow = dz * mesoGw;
                        for (int ddx = x0; ddx <= x1; ddx++)
                            corrMeso[dRow + ddx] = true;
                    }
                }
            }

            if (!anyCorrMeso)
            {
                Meter[] drySig = ComputeCarveSig3x3(terrain, coreMinX, coreMinZ, coreMaxX, coreMaxZ);
                return new MacroFlowTile(coreMinX, coreMinZ, coreMaxX, coreMaxZ, drySig, carveRev);
            }

            var cellToCorr = new int[gridW * gridW];
            Array.Fill(cellToCorr, -1);
            var corrGxList = new List<int>(480000);
            var corrGzList = new List<int>(480000);

            int etx0 = WorldToLocalTileCoord(originX - SeamBlendHalfWidthMeters);
            int etx1 = WorldToLocalTileCoord(maxX + SeamBlendHalfWidthMeters);
            int etz0 = WorldToLocalTileCoord(originZ - SeamBlendHalfWidthMeters);
            int etz1 = WorldToLocalTileCoord(maxZ + SeamBlendHalfWidthMeters);
            int eSpanX = etx1 - etx0 + 1;
            int eSpanZ = etz1 - etz0 + 1;
            var eNeeded = new bool[eSpanZ * eSpanX];

            for (int gz = 0; gz < gridW; gz++)
            {
                Meter wz = originZ + dx * (Fraction.Of(gz) + F0_5);
                int mgz = Math.Clamp(((wz - mesoMinZ) / mesoCell).FloorToInt(), 0, mesoGw - 1);
                int mRow = mgz * mesoGw;
                int gRow = gz * gridW;
                int ctz = WorldToLocalTileCoord(wz);
                ComputeAxisSeamBlend(ctz, LocalTileCoreSpanMeters * Fraction.Of(ctz), LocalTileCoreSpanMeters, SeamBlendHalfWidthMeters, wz, out int ntz, out Fraction bWz);
                for (int gx = 0; gx < gridW; gx++)
                {
                    Meter wx = originX + dx * (Fraction.Of(gx) + F0_5);
                    int mgx = Math.Clamp(((wx - mesoMinX) / mesoCell).FloorToInt(), 0, mesoGw - 1);
                    if (!corrMeso[mRow + mgx]) continue;

                    cellToCorr[gRow + gx] = corrGxList.Count;
                    corrGxList.Add(gx);
                    corrGzList.Add(gz);

                    int ctx = WorldToLocalTileCoord(wx);
                    ComputeAxisSeamBlend(ctx, LocalTileCoreSpanMeters * Fraction.Of(ctx), LocalTileCoreSpanMeters, SeamBlendHalfWidthMeters, wx, out int ntx, out Fraction bWx);
                    eNeeded[(ctz - etz0) * eSpanX + (ctx - etx0)] = true;
                    if (bWx > Fraction.Zero) eNeeded[(ctz - etz0) * eSpanX + (ntx - etx0)] = true;
                    if (bWz > Fraction.Zero) eNeeded[(ntz - etz0) * eSpanX + (ctx - etx0)] = true;
                    if (bWx > Fraction.Zero && bWz > Fraction.Zero) eNeeded[(ntz - etz0) * eSpanX + (ntx - etx0)] = true;
                }
            }

            int corrCount = corrGxList.Count;
            if (corrCount == 0)
            {
                Meter[] drySig = ComputeCarveSig3x3(terrain, coreMinX, coreMinZ, coreMaxX, coreMaxZ);
                return new MacroFlowTile(coreMinX, coreMinZ, coreMaxX, coreMaxZ, drySig, carveRev);
            }

            Meter[] carveSig = ComputeCarveSig3x3(terrain, originX, originZ, maxX, maxZ);

            // 2. Parallel prewarm Stage 1 erosion tiles required along corridor cells.
            var neededStage1 = new List<(int Tx, int Tz, int GridIdx)>(1024);
            for (int ez = 0; ez < eSpanZ; ez++)
                for (int ex = 0; ex < eSpanX; ex++)
                {
                    int gi = ez * eSpanX + ex;
                    if (eNeeded[gi]) neededStage1.Add((etx0 + ex, etz0 + ez, gi));
                }
            var eTileGrid = new LocalErosionTile[eSpanZ * eSpanX];
            Parallel.For(0, neededStage1.Count, i =>
            {
                var item = neededStage1[i];
                eTileGrid[item.GridIdx] = owner.GetOrBuildErosionTile(item.Tx, item.Tz);
            });

            int[] corrGx = corrGxList.ToArray();
            int[] corrGz = corrGzList.ToArray();
            var zSurf = new Meter[corrCount];
            var localQ = new DischargeM3PerSec[corrCount];
            var rawCarve = new Meter[corrCount];
            SpeedMps runoffGainMps = AlpineRunoffRateMps - BaseRunoffRateMps;

            Parallel.For(0, corrCount, c =>
            {
                int gx = corrGx[c];
                int gz = corrGz[c];
                Meter wx = originX + dx * (Fraction.Of(gx) + F0_5);
                Meter wz = originZ + dx * (Fraction.Of(gz) + F0_5);

                int ctx = WorldToLocalTileCoord(wx);
                int ctz = WorldToLocalTileCoord(wz);
                ComputeAxisSeamBlend(ctx, LocalTileCoreSpanMeters * Fraction.Of(ctx), LocalTileCoreSpanMeters, SeamBlendHalfWidthMeters, wx, out int ntx, out Fraction bWx);
                ComputeAxisSeamBlend(ctz, LocalTileCoreSpanMeters * Fraction.Of(ctz), LocalTileCoreSpanMeters, SeamBlendHalfWidthMeters, wz, out int ntz, out Fraction bWz);

                Meter ze;
                if (bWx <= Fraction.Zero && bWz <= Fraction.Zero)
                {
                    ze = eTileGrid[(ctz - etz0) * eSpanX + (ctx - etx0)].SampleSurfaceOnly(wx, wz);
                }
                else
                {
                    ComputeSeamWeights(bWx, bWz, out Fraction w00, out Fraction w10, out Fraction w01, out Fraction w11);
                    Fraction zAcc = eTileGrid[(ctz - etz0) * eSpanX + (ctx - etx0)].SampleSurfaceOnly(wx, wz).Meters() * w00;
                    if (w10 > Fraction.Zero) zAcc += eTileGrid[(ctz - etz0) * eSpanX + (ntx - etx0)].SampleSurfaceOnly(wx, wz).Meters() * w10;
                    if (w01 > Fraction.Zero) zAcc += eTileGrid[(ntz - etz0) * eSpanX + (ctx - etx0)].SampleSurfaceOnly(wx, wz).Meters() * w01;
                    if (w11 > Fraction.Zero) zAcc += eTileGrid[(ntz - etz0) * eSpanX + (ntx - etx0)].SampleSurfaceOnly(wx, wz).Meters() * w11;
                    ze = Meter.Max(MinElevMeters, Meter.Meters(zAcc));
                }

                zSurf[c] = ze;
                rawCarve[c] = Meter.Max(Meter.Zero, SamplePostMacroMeters(terrain, wx, wz) - ze);
                Fraction alpineT = ComputeAlpineRunoffBlend(terrain, ze);
                SpeedMps rRate = BaseRunoffRateMps + runoffGainMps * alpineT;
                localQ[c] = DischargeM3PerSec.FromRunoff(rRate, cellArea) * BankfullFlowScaleFrac;
            });

            // 3. Detect standing lake/tarn sinks inside macro core and configure inflows/outlets.
            var isLakeCell = new bool[corrCount];
            var lakeCapWy = new Meter[corrCount];
            var isLakeMeso = new bool[mesoGw * mesoGw];
            Meter coreLakeMinX = coreMinX + M8_0;
            Meter coreLakeMaxX = coreMaxX - M8_0;
            Meter coreLakeMinZ = coreMinZ + M8_0;
            Meter coreLakeMaxZ = coreMaxZ - M8_0;
            Parallel.For(0, corrCount, c =>
            {
                Meter wx = originX + dx * (Fraction.Of(corrGx[c]) + F0_5);
                Meter wz = originZ + dx * (Fraction.Of(corrGz[c]) + F0_5);
                if (wx < coreLakeMinX || wx > coreLakeMaxX || wz < coreLakeMinZ || wz > coreLakeMaxZ)
                    return;
                Meter md = terrain.SampleMacroCarveOffsetMeters(wx, wz);
                if (terrain.Hydrology.TrySampleStandingLakeAt(wx, wz, zSurf[c], md, Meter.Zero, out WaterSample lakeS, out _, checkErodedRim: true))
                {
                    isLakeCell[c] = true;
                    lakeCapWy[c] = Meter.Max(zSurf[c], lakeS.WaterSurfaceMeters);
                }
            });

            var inflowQ = new DischargeM3PerSec[corrCount];
            var isMesoSeed = new bool[corrCount];
            var mesoSeedBaseQ = new DischargeM3PerSec[corrCount];
            var mesoSeedChainDist = new Meter[corrCount];
            var isOutletBoundary = new bool[corrCount];
            var outletFloor = new Meter[corrCount];
            DischargeM3PerSec minInflowQ = DischargeM3PerSec.M3PerSec(Fraction.Of(0.002));
            Fraction invBf = Fraction.One / BankfullFlowScaleFrac;
            int outletCount = 0;

            for (int c = 0; c < corrCount; c++)
            {
                if (!isLakeCell[c]) continue;
                Meter wx = originX + dx * (Fraction.Of(corrGx[c]) + F0_5);
                Meter wz = originZ + dx * (Fraction.Of(corrGz[c]) + F0_5);
                int mgx = Math.Clamp(((wx - mesoMinX) / mesoCell).FloorToInt(), 0, mesoGw - 1);
                int mgz = Math.Clamp(((wz - mesoMinZ) / mesoCell).FloorToInt(), 0, mesoGw - 1);
                isLakeMeso[mgz * mesoGw + mgx] = true;
                isOutletBoundary[c] = true;
                outletFloor[c] = lakeCapWy[c];
                outletCount++;
            }

            for (int mgz = mgMinZ; mgz <= mgMaxZ; mgz++)
            {
                for (int mgx = mgMinX; mgx <= mgMaxX; mgx++)
                {
                    int mIdx = mgz * mesoGw + mgx;
                    bool isIn = IsMesoCellInLocalTile(mgx, mgz, mesoMinX, mesoMinZ, mesoCell, originX, originZ, maxX, maxZ, dx);
                    if (isIn)
                    {
                        if (mesoIsHead[mIdx] && !isLakeMeso[mIdx])
                        {
                            int hc = FindLowestCorridorCellInMesoCell(mgx, mgz, mesoMinX, mesoMinZ, mesoCell, originX, originZ, dx, gridW, cellToCorr, zSurf);
                            if (hc >= 0 && !isLakeCell[hc])
                            {
                                isMesoSeed[hc] = true;
                                DischargeM3PerSec qbH = mesoQ[mIdx] * invBf;
                                if (qbH > mesoSeedBaseQ[hc]) mesoSeedBaseQ[hc] = qbH;
                                if (mesoChainDist[mIdx] > mesoSeedChainDist[hc]) mesoSeedChainDist[hc] = mesoChainDist[mIdx];
                            }
                        }
                        if (isLakeMeso[mIdx] && mesoChannel[mIdx])
                        {
                            int mRecL = mesoRec[mIdx];
                            if (mRecL >= 0)
                            {
                                int rgxL = mRecL % mesoGw;
                                int rgzL = mRecL / mesoGw;
                                if (!isLakeMeso[mRecL] && IsMesoCellInLocalTile(rgxL, rgzL, mesoMinX, mesoMinZ, mesoCell, originX, originZ, maxX, maxZ, dx))
                                {
                                    int ecL = FindLowestEdgeCorridorCellInMesoCell(mgx, mgz, rgxL, rgzL, mesoMinX, mesoMinZ, mesoCell, originX, originZ, dx, gridW, cellToCorr, zSurf);
                                    if (ecL >= 0 && !isLakeCell[ecL])
                                    {
                                        inflowQ[ecL] += mesoQ[mIdx];
                                        isMesoSeed[ecL] = true;
                                        mesoSeedBaseQ[ecL] += mesoQ[mIdx] * invBf;
                                        if (mesoChainDist[mIdx] > mesoSeedChainDist[ecL]) mesoSeedChainDist[ecL] = mesoChainDist[mIdx];
                                    }
                                }
                            }
                        }
                        if (mesoChannel[mIdx] && mesoRec[mIdx] < 0)
                        {
                            int sc = FindLowestCorridorCellInMesoCell(mgx, mgz, mesoMinX, mesoMinZ, mesoCell, originX, originZ, dx, gridW, cellToCorr, zSurf);
                            if (sc >= 0 && !isOutletBoundary[sc])
                            {
                                isOutletBoundary[sc] = true;
                                outletFloor[sc] = zSurf[sc];
                                outletCount++;
                            }
                        }
                        continue;
                    }

                    int mRec = mesoRec[mIdx];
                    if (mRec < 0) continue;
                    int rgx = mRec % mesoGw;
                    int rgz = mRec / mesoGw;
                    if (!IsMesoCellInLocalTile(rgx, rgz, mesoMinX, mesoMinZ, mesoCell, originX, originZ, maxX, maxZ, dx))
                        continue;

                    DischargeM3PerSec qEnter = mesoQ[mIdx];
                    if (qEnter <= minInflowQ && !mesoChannel[mIdx]) continue;

                    int bc = FindLowestEdgeCorridorCellInMesoCell(mgx, mgz, rgx, rgz, mesoMinX, mesoMinZ, mesoCell, originX, originZ, dx, gridW, cellToCorr, zSurf);
                    if (bc < 0) continue;
                    inflowQ[bc] += qEnter;
                    if (mesoChannel[mIdx])
                    {
                        isMesoSeed[bc] = true;
                        mesoSeedBaseQ[bc] += qEnter * invBf;
                        if (mesoChainDist[mIdx] > mesoSeedChainDist[bc]) mesoSeedChainDist[bc] = mesoChainDist[mIdx];
                    }
                }
            }

            var channelExitCoords = new List<(int Gx, int Gz)>(64);
            for (int c = 0; c < corrCount; c++)
            {
                int gx = corrGx[c];
                int gz = corrGz[c];
                if (gx != 0 && gx != gridW - 1 && gz != 0 && gz != gridW - 1) continue;

                Meter wx = originX + dx * (Fraction.Of(gx) + F0_5);
                Meter wz = originZ + dx * (Fraction.Of(gz) + F0_5);
                int mgx = Math.Clamp(((wx - mesoMinX) / mesoCell).FloorToInt(), 0, mesoGw - 1);
                int mgz = Math.Clamp(((wz - mesoMinZ) / mesoCell).FloorToInt(), 0, mesoGw - 1);
                int mIdxB = mgz * mesoGw + mgx;
                int mRec = mesoRec[mIdxB];
                bool mesoExitsTile = mRec < 0 || !IsMesoCellInLocalTile(mRec % mesoGw, mRec / mesoGw, mesoMinX, mesoMinZ, mesoCell, originX, originZ, maxX, maxZ, dx);
                if (!mesoExitsTile) continue;

                if (mesoChannel[mIdxB])
                {
                    if (!isOutletBoundary[c])
                    {
                        isOutletBoundary[c] = true;
                        outletFloor[c] = zSurf[c];
                        outletCount++;
                    }
                    channelExitCoords.Add((gx, gz));
                }
                else
                {
                    Meter outX = wx + (gx == 0 ? -M16_0 : gx == gridW - 1 ? M16_0 : Meter.Zero);
                    Meter outZ = wz + (gz == 0 ? -M16_0 : gz == gridW - 1 ? M16_0 : Meter.Zero);
                    Meter outPm = SamplePostMacroMeters(terrain, outX, outZ);
                    if (outPm < zSurf[c] && !isOutletBoundary[c])
                    {
                        isOutletBoundary[c] = true;
                        outletFloor[c] = Meter.Max(zSurf[c], mesoFilled[mIdxB]);
                        outletCount++;
                    }
                }
            }

            for (int ce = 0; ce < channelExitCoords.Count; ce++)
            {
                (int ex, int ez) = channelExitCoords[ce];
                int ec = cellToCorr[ez * gridW + ex];
                Meter maxCollarZ = zSurf[ec] + M1_5;
                if (ez == 0 || ez == gridW - 1)
                {
                    for (int off = -4; off <= 4; off++)
                    {
                        int nx = ex + off;
                        if ((uint)nx >= (uint)gridW) continue;
                        int nc = cellToCorr[ez * gridW + nx];
                        if (nc >= 0 && !isOutletBoundary[nc] && zSurf[nc] <= maxCollarZ)
                        {
                            isOutletBoundary[nc] = true;
                            outletFloor[nc] = zSurf[nc];
                            outletCount++;
                        }
                    }
                }
                if (ex == 0 || ex == gridW - 1)
                {
                    for (int off = -4; off <= 4; off++)
                    {
                        int nz = ez + off;
                        if ((uint)nz >= (uint)gridW) continue;
                        int nc = cellToCorr[nz * gridW + ex];
                        if (nc >= 0 && !isOutletBoundary[nc] && zSurf[nc] <= maxCollarZ)
                        {
                            isOutletBoundary[nc] = true;
                            outletFloor[nc] = zSurf[nc];
                            outletCount++;
                        }
                    }
                }
            }

            // 4. Corridor-masked Priority-Flood + D8 accumulation.
            var filled = new Meter[corrCount];
            var visited = new bool[corrCount];
            var popOrder = new int[corrCount];
            var heapIdx = new int[corrCount + 4];
            var heapKey = new Meter[corrCount + 4];
            var heapTie = new long[corrCount + 4];
            int worldGx0 = (int)(originX / dx).FloorToInt();
            int worldGz0 = (int)(originZ / dx).FloorToInt();

            int heapCount = 0;
            for (int c = 0; c < corrCount; c++)
            {
                bool isOut = isOutletBoundary[c];
                visited[c] = isOut;
                filled[c] = isOut ? Meter.Max(zSurf[c], outletFloor[c]) : zSurf[c];
                if (isOut)
                {
                    long tie = ((long)(worldGz0 + corrGz[c]) << 32) | (uint)(worldGx0 + corrGx[c]);
                    HeapPush(heapIdx, heapKey, heapTie, ref heapCount, c, filled[c], tie);
                }
            }

            int popCount = 0;
            while (popCount < corrCount)
            {
                if (heapCount == 0)
                {
                    int minUnv = -1;
                    Meter minUnvZ = Meter.Create(1e12);
                    for (int c = 0; c < corrCount; c++)
                    {
                        if (!visited[c] && zSurf[c] < minUnvZ)
                        {
                            minUnvZ = zSurf[c];
                            minUnv = c;
                        }
                    }
                    if (minUnv < 0) break;
                    visited[minUnv] = true;
                    isOutletBoundary[minUnv] = true;
                    filled[minUnv] = zSurf[minUnv];
                    long tieU = ((long)(worldGz0 + corrGz[minUnv]) << 32) | (uint)(worldGx0 + corrGx[minUnv]);
                    HeapPush(heapIdx, heapKey, heapTie, ref heapCount, minUnv, filled[minUnv], tieU);
                }

                while (heapCount > 0)
                {
                    HeapPop(heapIdx, heapKey, heapTie, ref heapCount, out int cur, out Meter curF);
                    popOrder[popCount++] = cur;
                    int cx = corrGx[cur];
                    int cz = corrGz[cur];
                    for (int d = 0; d < 8; d++)
                    {
                        int nx = cx + Dx8[d];
                        int nz = cz + Dz8[d];
                        if ((uint)nx >= (uint)gridW || (uint)nz >= (uint)gridW) continue;
                        int nb = cellToCorr[nz * gridW + nx];
                        if (nb < 0 || visited[nb]) continue;
                        visited[nb] = true;
                        Meter minNext = curF + PriorityFloodEpsMeters;
                        Meter zNb = zSurf[nb];
                        filled[nb] = zNb <= minNext ? minNext : zNb;
                        long tie = ((long)(worldGz0 + nz) << 32) | (uint)(worldGx0 + nx);
                        HeapPush(heapIdx, heapKey, heapTie, ref heapCount, nb, filled[nb], tie);
                    }
                }
            }

            var dist8 = new Meter[8];
            for (int d = 0; d < 8; d++)
                dist8[d] = dx * MfdChannelDistWeights[d];

            var d8Rec = new int[corrCount];
            var d8Slope = new Fraction[corrCount];
            var qBaseD8 = new DischargeM3PerSec[corrCount];
            var deficitQ = new DischargeM3PerSec[corrCount];
            for (int c = 0; c < corrCount; c++)
                qBaseD8[c] = (localQ[c] + inflowQ[c]) * invBf;

            for (int k = popCount - 1; k >= 0; k--)
            {
                int c = popOrder[k];
                if (isOutletBoundary[c])
                {
                    d8Rec[c] = -1;
                    d8Slope[c] = Fraction.Zero;
                    continue;
                }
                int cx = corrGx[c];
                int cz = corrGz[c];
                Meter zc = filled[c];
                bool onFlat = (zc - zSurf[c]) > M0_01;
                Meter flatEpsTol = PriorityFloodEpsMeters * Fraction.Of(4.0);
                Fraction bestSteepS = Fraction.Zero;
                int bSteepRec = -1;
                Fraction bestFlatS = Fraction.Zero;
                Meter bestFlatBed = Meter.Create(1e12);
                int bFlatRec = -1;
                for (int d = 0; d < 8; d++)
                {
                    int nx = cx + Dx8[d];
                    int nz = cz + Dz8[d];
                    if ((uint)nx >= (uint)gridW || (uint)nz >= (uint)gridW) continue;
                    int nb = cellToCorr[nz * gridW + nx];
                    if (nb < 0) continue;
                    Meter drop = zc - filled[nb];
                    if (drop <= Meter.Zero) continue;
                    Fraction s = drop / dist8[d];
                    if (onFlat && drop <= flatEpsTol)
                    {
                        Meter nbBed = zSurf[nb];
                        if (bFlatRec < 0 || nbBed < bestFlatBed || (nbBed == bestFlatBed && s > bestFlatS))
                        {
                            bestFlatBed = nbBed;
                            bestFlatS = s;
                            bFlatRec = nb;
                        }
                    }
                    else if (s > bestSteepS)
                    {
                        bestSteepS = s;
                        bSteepRec = nb;
                    }
                }
                int bRec = bSteepRec >= 0 ? bSteepRec : bFlatRec;
                Fraction bestS = bSteepRec >= 0 ? bestSteepS : bestFlatS;
                d8Rec[c] = bRec;
                d8Slope[c] = bestS;
                if (bRec >= 0)
                    qBaseD8[bRec] += qBaseD8[c];
            }

            for (int c = 0; c < corrCount; c++)
            {
                if (isMesoSeed[c] && inflowQ[c] <= DischargeM3PerSec.Zero && mesoSeedBaseQ[c] > qBaseD8[c])
                    deficitQ[c] = mesoSeedBaseQ[c] - qBaseD8[c];
            }
            for (int k = popCount - 1; k >= 0; k--)
            {
                int c = popOrder[k];
                int rec = d8Rec[c];
                if (rec >= 0 && deficitQ[c] > DischargeM3PerSec.Zero)
                    deficitQ[rec] += deficitQ[c];
            }

            // 5. Trace thalwegs and solve open-channel hydraulics along unified macro channels.
            var isThalweg = new bool[corrCount];
            var qEff = new DischargeM3PerSec[corrCount];
            var thalwegWaterY = new Meter[corrCount];
            var thalwegWidth = new Meter[corrCount];
            var thalwegMeanDepth = new Meter[corrCount];
            var thalwegCenterDepth = new Meter[corrCount];
            var thalwegSpeed = new SpeedMps[corrCount];
            var thalwegSlope = new ChannelSlope[corrCount];
            var thalwegFroude = new FroudeNumber[corrCount];
            var thalwegDirX = new Fraction[corrCount];
            var thalwegDirZ = new Fraction[corrCount];
            var thalwegInCount = new int[corrCount];
            var chainDist = new Meter[corrCount];

            for (int c = 0; c < corrCount; c++)
            {
                if (isMesoSeed[c])
                    chainDist[c] = mesoSeedChainDist[c];
            }

            for (int k = popCount - 1; k >= 0; k--)
            {
                int c = popOrder[k];
                if (!isThalweg[c] && !isMesoSeed[c]) continue;

                int rec = d8Rec[c];
                // Defer headwater initiation past undrained closed micro-basins (> 0.25 m ponding below sill)
                // to the downstream spill lip so headwater rills do not float above dry kettle depressions.
                if (!isThalweg[c] && !isLakeCell[c] && (filled[c] - zSurf[c]) > M0_25 && rec >= 0)
                {
                    if (!isMesoSeed[rec]) isMesoSeed[rec] = true;
                    Fraction sxPit = Fraction.Of(corrGx[rec] - corrGx[c]);
                    Fraction szPit = Fraction.Of(corrGz[rec] - corrGz[c]);
                    Meter segLenPit = dx * (sxPit * sxPit + szPit * szPit).Sqrt();
                    if (chainDist[c] + segLenPit > chainDist[rec])
                        chainDist[rec] = chainDist[c] + segLenPit;
                    continue;
                }

                DischargeM3PerSec qb = qBaseD8[c] + deficitQ[c];
                if (qb < MinRillBaseQM3PerSec)
                    qb = MinRillBaseQM3PerSec;
                qEff[c] = qb;
                isThalweg[c] = true;

                if (rec >= 0)
                {
                    isThalweg[rec] = true;
                    thalwegInCount[rec]++;
                }

                ChannelSlope hydSlope = ChannelSlope.Max(MinHydSlope, ChannelSlope.Ratio(d8Slope[c]));
                HydrologyField.SolveOpenChannelHydraulics(
                    qb, hydSlope,
                    out Meter widthM, out Meter meanDepthM, out Meter centerDepthM,
                    out SpeedMps speedMps, out _, out FroudeNumber froudeNum);

                thalwegWaterY[c] = Meter.Max(zSurf[c] + centerDepthM, filled[c] + M0_02);
                thalwegWidth[c] = widthM;
                thalwegMeanDepth[c] = meanDepthM;
                thalwegCenterDepth[c] = centerDepthM;
                thalwegSpeed[c] = speedMps;
                thalwegSlope[c] = hydSlope;
                thalwegFroude[c] = froudeNum;

                if (rec >= 0)
                {
                    Fraction ddx = Fraction.Of(corrGx[rec] - corrGx[c]);
                    Fraction ddz = Fraction.Of(corrGz[rec] - corrGz[c]);
                    Fraction dlen = (ddx * ddx + ddz * ddz).Sqrt();
                    if (dlen > F1e_6)
                    {
                        thalwegDirX[c] = ddx / dlen;
                        thalwegDirZ[c] = ddz / dlen;
                    }
                }
                else if (thalwegInCount[c] > 0)
                {
                    thalwegDirX[c] = Fraction.One;
                    thalwegDirZ[c] = Fraction.Zero;
                }
            }

            // Pass A (headwater -> outlet): enforce downhill monotonicity and lake-surface caps.
            for (int k = popCount - 1; k >= 0; k--)
            {
                int c = popOrder[k];
                if (!isThalweg[c]) continue;
                if (isLakeCell[c] && thalwegWaterY[c] > lakeCapWy[c])
                    thalwegWaterY[c] = lakeCapWy[c];
                int rec = d8Rec[c];
                if (rec >= 0 && isThalweg[rec])
                {
                    if (thalwegWaterY[rec] > thalwegWaterY[c])
                        thalwegWaterY[rec] = Meter.Max(zSurf[rec] + M0_01, thalwegWaterY[c]);
                    if (isLakeCell[rec] && thalwegWaterY[rec] > lakeCapWy[rec])
                        thalwegWaterY[rec] = lakeCapWy[rec];
                    Fraction sx = Fraction.Of(corrGx[rec] - corrGx[c]);
                    Fraction sz = Fraction.Of(corrGz[rec] - corrGz[c]);
                    Meter segLen = dx * (sx * sx + sz * sz).Sqrt();
                    if (chainDist[c] + segLen > chainDist[rec])
                        chainDist[rec] = chainDist[c] + segLen;
                }
            }

            // Pass B (outlet -> headwater): propagate backwater floors strictly uphill so ay >= thalwegWaterY[rec] everywhere.
            for (int k = 0; k < popCount; k++)
            {
                int c = popOrder[k];
                if (!isThalweg[c]) continue;
                int rec = d8Rec[c];
                if (rec >= 0 && isThalweg[rec] && thalwegWaterY[c] < thalwegWaterY[rec])
                    thalwegWaterY[c] = thalwegWaterY[rec];
            }

            // Detect enclosed micro-basins (> 0.30 m Priority-Flood ponding) bounded inside the corridor and flood
            // them level as WaterKind.Tarn. Basins opening onto uncorridored floodplains (zSurf < pondLevel) are left as streams.
            var isLocalTarn = new bool[corrCount];
            var pondChecked = new bool[corrCount];
            var tarnWy = new Meter[corrCount];
            var pondBfs = new Queue<int>(32);
            var pondMembers = new List<int>(32);
            Meter m0_10 = Meter.Create(0.10);
            for (int c = 0; c < corrCount; c++)
            {
                if (!isThalweg[c] || isLakeCell[c] || pondChecked[c]) continue;
                if ((filled[c] - zSurf[c]) <= M0_30) continue;
                Meter pondLevel = filled[c];
                pondChecked[c] = true;
                pondBfs.Clear();
                pondMembers.Clear();
                pondBfs.Enqueue(c);
                pondMembers.Add(c);
                bool enclosed = true;
                while (pondBfs.Count > 0)
                {
                    int curB = pondBfs.Dequeue();
                    int gxB = corrGx[curB];
                    int gzB = corrGz[curB];
                    for (int d = 0; d < 8; d++)
                    {
                        int nx = gxB + Dx8[d];
                        int nz = gzB + Dz8[d];
                        if ((uint)nx >= (uint)gridW || (uint)nz >= (uint)gridW)
                        {
                            enclosed = false;
                            continue;
                        }
                        int nb = cellToCorr[nz * gridW + nx];
                        if (nb < 0)
                        {
                            Meter wxOut = originX + dx * (Fraction.Of(nx) + F0_5);
                            Meter wzOut = originZ + dx * (Fraction.Of(nz) + F0_5);
                            if (owner.SampleStage1ErodedMeters(wxOut, wzOut) < pondLevel - m0_10)
                                enclosed = false;
                            continue;
                        }
                        if (isLakeCell[nb])
                        {
                            if (lakeCapWy[nb] < pondLevel - m0_10)
                                enclosed = false;
                            continue;
                        }
                        if (pondChecked[nb]) continue;
                        if (zSurf[nb] < pondLevel - M0_01)
                        {
                            pondChecked[nb] = true;
                            pondBfs.Enqueue(nb);
                            pondMembers.Add(nb);
                        }
                    }
                }
                // HydrologyField resolves coarse basins >= 24 m x 24 m on legacy profiles; on true-scale Rockies,
                // HydrologyField only handles high-alpine glacial cirque tarns (>= 3400 m ASL), so genuinely deep
                // enclosed 2 m eroded valley basins (>= 0.90 m and > 1.35x normal channel depth, < 2048 cells)
                // also fill hydrostatically to their true eroded spill rim instead of over-seeding flowing-channel head.
                bool fillAsLocalTarn = false;
                if (enclosed)
                {
                    if (!terrain.IsTrueScaleRockies)
                    {
                        fillAsLocalTarn = pondMembers.Count < 144;
                    }
                    else if (pondMembers.Count < 2048)
                    {
                        Meter maxPondDepth = Meter.Zero;
                        Meter maxThCenterDepth = Meter.Zero;
                        for (int m = 0; m < pondMembers.Count; m++)
                        {
                            int mc = pondMembers[m];
                            Meter pd = pondLevel - zSurf[mc];
                            if (pd > maxPondDepth) maxPondDepth = pd;
                            if (isThalweg[mc] && thalwegCenterDepth[mc] > maxThCenterDepth)
                                maxThCenterDepth = thalwegCenterDepth[mc];
                        }
                        Meter minDepthFloor = pondMembers.Count < 144 ? M0_30 : Meter.Create(1.40);
                        Meter deepBasinThreshold = Meter.Max(minDepthFloor, maxThCenterDepth * Fraction.Of(2.0));
                        if (maxPondDepth > deepBasinThreshold)
                            fillAsLocalTarn = true;
                    }
                }
                if (fillAsLocalTarn)
                {
                    for (int m = 0; m < pondMembers.Count; m++)
                    {
                        int mc = pondMembers[m];
                        if ((pondLevel - zSurf[mc]) < M0_15)
                            continue;
                        bool nearLowerLake = false;
                        int gxm = corrGx[mc], gzm = corrGz[mc];
                        for (int dzL = -3; dzL <= 3 && !nearLowerLake; dzL++)
                        {
                            int nzl = gzm + dzL;
                            if ((uint)nzl >= (uint)gridW) continue;
                            for (int dxL = -3; dxL <= 3; dxL++)
                            {
                                int nxl = gxm + dxL;
                                if ((uint)nxl >= (uint)gridW) continue;
                                int nbL = cellToCorr[nzl * gridW + nxl];
                                if (nbL >= 0 && isLakeCell[nbL] && lakeCapWy[nbL] < pondLevel - m0_10)
                                {
                                    nearLowerLake = true;
                                    break;
                                }
                            }
                        }
                        if (nearLowerLake) continue;
                        isLocalTarn[mc] = true;
                        tarnWy[mc] = pondLevel;
                    }
                }
            }

            // 6. Corridor multi-source Euclidean thalweg distance propagation.
            var nearestThalwegIdx = new int[corrCount];
            var distToThalwegM = new Meter[corrCount];
            ComputeCorridorThalwegEdt(isThalweg, thalwegWidth, qEff, thalwegWaterY, thalwegCenterDepth, thalwegSlope, zSurf, rawCarve, corrGx, corrGz, cellToCorr, gridW, dx, nearestThalwegIdx, distToThalwegM);

            // 7. Extract seamless macro CoreSegments and bucket by 64 m tile.
            var nodeX = new Meter[corrCount];
            var nodeZ = new Meter[corrCount];
            for (int c = 0; c < corrCount; c++)
            {
                nodeX[c] = originX + dx * (Fraction.Of(corrGx[c]) + F0_5);
                nodeZ[c] = originZ + dx * (Fraction.Of(corrGz[c]) + F0_5);
            }

            var uniquePrev = new int[corrCount];
            Array.Fill(uniquePrev, -1);
            for (int c = 0; c < corrCount; c++)
            {
                if (!isThalweg[c]) continue;
                int rec = d8Rec[c];
                if (rec >= 0 && isThalweg[rec] && thalwegInCount[rec] == 1)
                    uniquePrev[rec] = c;
            }

            var smoothX = (Meter[])nodeX.Clone();
            var smoothZ = (Meter[])nodeZ.Clone();
            Meter cornerDevMax = Meter.Create(0.10);
            Meter smoothShiftCap = Meter.Create(0.15);
            Fraction f0_20 = Fraction.Of(0.20);
            Fraction f0_60 = Fraction.Of(0.60);
            for (int c = 0; c < corrCount; c++)
            {
                if (!isThalweg[c] || thalwegInCount[c] != 1) continue;
                int gx = corrGx[c], gz = corrGz[c];
                if (gx < 5 || gx >= gridW - 5 || gz < 5 || gz >= gridW - 5) continue;
                int prev = uniquePrev[c];
                int next = d8Rec[c];
                if (prev >= 0 && next >= 0 && isThalweg[next])
                {
                    Fraction dxPrevNext = (nodeX[next] - nodeX[prev]).Meters();
                    Fraction dzPrevNext = (nodeZ[next] - nodeZ[prev]).Meters();
                    Fraction spanLen = (dxPrevNext * dxPrevNext + dzPrevNext * dzPrevNext).Sqrt();
                    Meter cornerDev = spanLen > F1e_6
                        ? Meter.Meters(((nodeX[c] - nodeX[prev]).Meters() * dzPrevNext - (nodeZ[c] - nodeZ[prev]).Meters() * dxPrevNext).Abs() / spanLen)
                        : Meter.Zero;
                    if (cornerDev <= cornerDevMax)
                    {
                        Meter sx = nodeX[prev] * f0_20 + nodeX[c] * f0_60 + nodeX[next] * f0_20;
                        Meter sz = nodeZ[prev] * f0_20 + nodeZ[c] * f0_60 + nodeZ[next] * f0_20;
                        Fraction ox = (sx - nodeX[c]).Meters();
                        Fraction oz = (sz - nodeZ[c]).Meters();
                        Meter mag = Meter.Meters((ox * ox + oz * oz).Sqrt());
                        if (mag > smoothShiftCap)
                        {
                            Fraction sc = smoothShiftCap / mag;
                            sx = nodeX[c] + Meter.Meters(ox * sc);
                            sz = nodeZ[c] + Meter.Meters(oz * sc);
                        }
                        smoothX[c] = sx;
                        smoothZ[c] = sz;
                    }
                }
            }

            var bucketLists = new Dictionary<(int Tx, int Tz), List<StreamReachSegment>>(1024);
            var emitted = new bool[corrCount];
            Meter maxPerpSagM = Meter.Create(0.05);
            Meter maxVertSagM = Meter.Create(0.15);

            for (int c = 0; c < corrCount; c++)
            {
                if (!isThalweg[c] || emitted[c]) continue;
                int rec0 = d8Rec[c];
                if (rec0 < 0 || !isThalweg[rec0]) continue;
                if (!IsCoordInCore(smoothX[c], smoothZ[c], coreMinX, coreMinZ, coreMaxX, coreMaxZ))
                    continue;

                int prev = uniquePrev[c];
                if (prev >= 0
                    && IsNodeInteriorMergeable(c, isThalweg, thalwegInCount, smoothX, smoothZ, coreMinX, coreMinZ, coreMaxX, coreMaxZ)
                    && IsCoordInCore(smoothX[prev], smoothZ[prev], coreMinX, coreMinZ, coreMaxX, coreMaxZ))
                    continue;

                int cur = c;
                while (cur >= 0 && !emitted[cur])
                {
                    int nxt = d8Rec[cur];
                    if (nxt < 0 || !isThalweg[nxt]) break;
                    if (!IsCoordInCore(smoothX[cur], smoothZ[cur], coreMinX, coreMinZ, coreMaxX, coreMaxZ))
                        break;

                    int end = nxt;
                    var skipped = new List<int>(4);
                    while (IsNodeInteriorMergeable(end, isThalweg, thalwegInCount, smoothX, smoothZ, coreMinX, coreMinZ, coreMaxX, coreMaxZ)
                        && !isLakeCell[end] && !isLocalTarn[end])
                    {
                        int cand = d8Rec[end];
                        if (cand < 0 || !isThalweg[cand]) break;
                        if (!IsCoordInCore(smoothX[cand], smoothZ[cand], coreMinX, coreMinZ, coreMaxX, coreMaxZ))
                            break;

                        Fraction cdx = (smoothX[cand] - smoothX[cur]).Meters();
                        Fraction cdz = (smoothZ[cand] - smoothZ[cur]).Meters();
                        Fraction clenSq = cdx * cdx + cdz * cdz;
                        Meter clen = Meter.Meters(clenSq.Sqrt());
                        if (clen > M8_0) break;

                        bool sagOk = true;
                        Fraction safeLen = Fraction.Max(F1e_6, clen.Meters());
                        Fraction safeLenSq = Fraction.Max(F1e_6, clenSq);
                        Fraction ux = cdx / safeLen;
                        Fraction uz = cdz / safeLen;
                        Meter dWy = thalwegWaterY[cand] - thalwegWaterY[cur];
                        for (int s = 0; s < skipped.Count; s++)
                        {
                            int sk = skipped[s];
                            Fraction vx = (smoothX[sk] - smoothX[cur]).Meters();
                            Fraction vz = (smoothZ[sk] - smoothZ[cur]).Meters();
                            Meter perp = Meter.Meters((vx * uz - vz * ux).Abs());
                            if (perp > maxPerpSagM) { sagOk = false; break; }
                            Fraction tSk = ((vx * cdx + vz * cdz) / safeLenSq).Limit01();
                            Meter linWy = thalwegWaterY[cur] + dWy * tSk;
                            if ((linWy - thalwegWaterY[sk]).Abs() > maxVertSagM) { sagOk = false; break; }
                        }
                        if (sagOk)
                        {
                            Fraction vx = (smoothX[end] - smoothX[cur]).Meters();
                            Fraction vz = (smoothZ[end] - smoothZ[cur]).Meters();
                            if (Meter.Meters((vx * uz - vz * ux).Abs()) > maxPerpSagM)
                            {
                                sagOk = false;
                            }
                            else
                            {
                                Fraction tEnd = ((vx * cdx + vz * cdz) / safeLenSq).Limit01();
                                Meter linWy = thalwegWaterY[cur] + dWy * tEnd;
                                if ((linWy - thalwegWaterY[end]).Abs() > maxVertSagM) sagOk = false;
                            }
                        }
                        if (!sagOk) break;

                        skipped.Add(end);
                        end = cand;
                    }

                    emitted[cur] = true;
                    for (int s = 0; s < skipped.Count; s++)
                        emitted[skipped[s]] = true;

                    Meter ax = smoothX[cur];
                    Meter az = smoothZ[cur];
                    Meter bx = smoothX[end];
                    Meter bz = smoothZ[end];

                    bool inLakeA = isLakeCell[cur] || isLocalTarn[cur];
                    bool inLakeB = isLakeCell[end] || isLocalTarn[end];
                    if (!(inLakeA && inLakeB))
                    {
                        Fraction segDx = (bx - ax).Meters();
                        Fraction segDz = (bz - az).Meters();
                        Meter segLen = Meter.Meters((segDx * segDx + segDz * segDz).Sqrt());
                        if (segLen >= MinSegmentLengthMeters)
                        {
                            Meter ay = thalwegWaterY[cur];
                            Meter by = Meter.Min(ay, thalwegWaterY[end]);
                            DischargeM3PerSec midQ = (qEff[cur] + qEff[end]) * F0_5;
                            ChannelSlope segSlope = ChannelSlope.Max(MinHydSlope, ChannelSlope.Ratio(Meter.Max(Meter.Zero, ay - by) / segLen));
                            SpeedMps segSpeed = (thalwegSpeed[cur] + thalwegSpeed[end]) * F0_5;
                            FroudeNumber segFroude = FroudeNumber.Of((thalwegFroude[cur].Number() + thalwegFroude[end].Number()) * F0_5);
                            var seg = new StreamReachSegment(
                                ClassifyStreamKind(midQ),
                                ax, az, ay,
                                Meter.Max(MinChannelWidthMeters, thalwegWidth[cur]),
                                Meter.Max(MinMeanDepthMeters, thalwegMeanDepth[cur]),
                                bx, bz, by,
                                Meter.Max(MinChannelWidthMeters, thalwegWidth[end]),
                                Meter.Max(MinMeanDepthMeters, thalwegMeanDepth[end]),
                                chainDist[cur],
                                chainDist[cur] + segLen,
                                segSpeed,
                                midQ,
                                segSlope,
                                segFroude);

                            Meter segPad = Meter.Max(seg.StartWidthMeters, seg.EndWidthMeters) * F0_5 + Meter.Create(1.0);
                            int bTx0 = WorldToLocalTileCoord(Meter.Min(ax, bx) - segPad);
                            int bTx1 = WorldToLocalTileCoord(Meter.Max(ax, bx) + segPad);
                            int bTz0 = WorldToLocalTileCoord(Meter.Min(az, bz) - segPad);
                            int bTz1 = WorldToLocalTileCoord(Meter.Max(az, bz) + segPad);
                            for (int btz = bTz0; btz <= bTz1; btz++)
                            {
                                for (int btx = bTx0; btx <= bTx1; btx++)
                                {
                                    var key = (btx, btz);
                                    if (!bucketLists.TryGetValue(key, out List<StreamReachSegment>? bList))
                                        bucketLists[key] = bList = new List<StreamReachSegment>(16);
                                    bList.Add(seg);
                                }
                            }
                        }
                    }

                    cur = end;
                }
            }

            var buckets = new Dictionary<(int Tx, int Tz), StreamReachSegment[]>(bucketLists.Count);
            foreach (KeyValuePair<(int Tx, int Tz), List<StreamReachSegment>> kv in bucketLists)
                buckets[kv.Key] = kv.Value.ToArray();

            // 8. Pack compact corridor fields in parallel.
            var outQ = new DischargeM3PerSec[corrCount];
            var outWaterY = new Meter[corrCount];
            var outDepth = new Meter[corrCount];
            var outHalfW = new Meter[corrCount];
            var outDirX = new Fraction[corrCount];
            var outDirZ = new Fraction[corrCount];
            var outWet = new Fraction[corrCount];
            var outCarve = new Meter[corrCount];
            var outDistW = new Meter[corrCount];
            var outSpeed = new SpeedMps[corrCount];
            var outSlope = new ChannelSlope[corrCount];
            var outFroude = new FroudeNumber[corrCount];
            var outIsThalweg = new byte[corrCount];
            var outIsLocalTarn = new byte[corrCount];
            Fraction gentleSlopeMax = Fraction.Of(0.020);
            Meter gentleCreekFloodPad = Meter.Create(14.0);
            Meter gentleRiverFloodPad = Meter.Create(42.0);
            Meter riverBankPad = Meter.Create(12.0);
            Meter maxHydroFloatM = Meter.Create(0.20);

            // Hydrostatic shoreline continuity for gentle valley-floor creeks and rivers (slope <= 2%):
            // 8-connected flood-fill from the base wetted channel out to each cell's OWN nearest thalweg
            // water surface (zSurf < thalwegWaterY[nbNt]), flowing naturally around mid-channel bars
            // while stopping strictly at rising banks/ridges and never bleeding upstream WSE downstream.
            var gentleHydroConnected = new bool[corrCount];
            var hydroBfs = new Queue<int>(256);
            for (int c = 0; c < corrCount; c++)
            {
                if (isLocalTarn[c] || isLakeCell[c]) continue;
                int nt0 = nearestThalwegIdx[c];
                if (nt0 < 0) continue;
                DischargeM3PerSec q0 = qEff[nt0];
                if (q0 < CreekBaseQM3PerSec || thalwegSlope[nt0].RiseOverRun() > gentleSlopeMax) continue;
                Meter basePad = q0 >= RiverBaseQM3PerSec ? riverBankPad : M4_0;
                if (distToThalwegM[c] <= thalwegWidth[nt0] * F0_5 + basePad && zSurf[c] < thalwegWaterY[nt0])
                {
                    gentleHydroConnected[c] = true;
                    hydroBfs.Enqueue(c);
                }
            }
            while (hydroBfs.Count > 0)
            {
                int cur = hydroBfs.Dequeue();
                int gxc = corrGx[cur];
                int gzc = corrGz[cur];
                for (int d = 0; d < 8; d++)
                {
                    int nx = gxc + Dx8[d];
                    int nz = gzc + Dz8[d];
                    if ((uint)nx >= (uint)gridW || (uint)nz >= (uint)gridW) continue;
                    int nb = cellToCorr[nz * gridW + nx];
                    if (nb < 0 || gentleHydroConnected[nb] || isLocalTarn[nb] || isLakeCell[nb]) continue;
                    int nbNt = nearestThalwegIdx[nb];
                    if (nbNt < 0) continue;
                    DischargeM3PerSec nbQ = qEff[nbNt];
                    if (nbQ < CreekBaseQM3PerSec || thalwegSlope[nbNt].RiseOverRun() > gentleSlopeMax) continue;
                    Meter nbWy = thalwegWaterY[nbNt];
                    if (zSurf[nb] >= nbWy) continue;
                    Meter postMacroNb = zSurf[nb] + rawCarve[nb];
                    Meter postMacroNt = zSurf[nbNt] + rawCarve[nbNt];
                    // A creek ponded > 0.35 m above its post-macro valley floor behind a downstream sill
                    // forms a natural backwater basin that must fill hydrostatically out to its rising banks
                    // rather than truncating mid-basin with an unphysical vertical water wall.
                    bool isBackwaterBasin = nbWy > postMacroNt + M0_35;
                    Meter nbMaxPad = (nbQ >= RiverBaseQM3PerSec || isBackwaterBasin) ? gentleRiverFloodPad : gentleCreekFloodPad;
                    if (distToThalwegM[nb] > thalwegWidth[nbNt] * F0_5 + nbMaxPad) continue;
                    bool containedInCarvedFloor = nbWy <= postMacroNb + maxHydroFloatM
                        || (isBackwaterBasin && postMacroNb >= postMacroNt - M0_25)
                        || (terrain.IsTrueScaleRockies && nbQ >= RiverBaseQM3PerSec
                            && zSurf[nb] >= zSurf[nbNt] - M0_50
                            && nbWy <= zSurf[nb] + thalwegCenterDepth[nbNt] + maxHydroFloatM);
                    if (!containedInCarvedFloor) continue;
                    if (!isBackwaterBasin && nbQ < RiverBaseQM3PerSec && rawCarve[nb] <= M0_05) continue;
                    gentleHydroConnected[nb] = true;
                    hydroBfs.Enqueue(nb);
                }
            }

            Parallel.For(0, corrCount, c =>
            {
                Meter zs = zSurf[c];
                int nt = nearestThalwegIdx[c];
                Meter dThalweg = distToThalwegM[c];
                Meter ntHalfW = nt >= 0 ? thalwegWidth[nt] * F0_5 : Meter.Zero;
                Meter dWater = nt >= 0 ? Meter.Max(Meter.Zero, dThalweg - ntHalfW) : M100_0;
                outDistW[c] = dWater;

                if (isLocalTarn[c])
                {
                    outIsThalweg[c] = 1;
                    outIsLocalTarn[c] = 1;
                    outQ[c] = DischargeM3PerSec.Max(MinRillBaseQM3PerSec, isThalweg[c] ? qEff[c] : (nt >= 0 ? qEff[nt] : MinRillBaseQM3PerSec));
                    outWaterY[c] = tarnWy[c];
                    outDepth[c] = Meter.Max(M0_01, tarnWy[c] - zs);
                    outHalfW[c] = M4_0;
                    outDirX[c] = Fraction.Zero;
                    outDirZ[c] = Fraction.Zero;
                    outWet[c] = Fraction.One;
                    outSpeed[c] = SpeedMps.Zero;
                    outSlope[c] = ChannelSlope.Zero;
                    outFroude[c] = FroudeNumber.Zero;
                    outDistW[c] = Meter.Zero;
                    outCarve[c] = rawCarve[c];
                    return;
                }

                bool isTh = isThalweg[c];
                outIsThalweg[c] = isTh ? (byte)1 : (byte)0;

                DischargeM3PerSec cellQ = DischargeM3PerSec.Zero;
                Meter cellWy = zs;
                Meter cellDepth = Meter.Zero;
                Meter cellHalfW = Meter.Zero;
                Fraction cellFx = Fraction.Zero, cellFz = Fraction.Zero, cellWet = Fraction.Zero;
                SpeedMps cellSpd = SpeedMps.Zero;
                ChannelSlope cellSlp = ChannelSlope.Zero;
                FroudeNumber cellFr = FroudeNumber.Zero;

                if (nt >= 0)
                {
                    DischargeM3PerSec ntQ = isTh ? qEff[c] : qEff[nt];
                    bool ntCreekOrLarger = ntQ >= CreekBaseQM3PerSec;
                    bool inLake = isTh ? isLakeCell[c] : isLakeCell[nt];
                    Meter maxOpenDepth = (isTh ? thalwegCenterDepth[c] : thalwegCenterDepth[nt]) + M0_05;
                    Meter reach = Meter.Max(M0_75, ntHalfW) + M1_5;
                    Meter rillTightReach = Meter.Max(M0_55, ntHalfW + M0_25);
                    Meter candCellWy = isTh ? thalwegWaterY[c] : thalwegWaterY[nt];
                    Meter rawD = candCellWy - zs;
                    ChannelSlope ntSlope = isTh ? thalwegSlope[c] : thalwegSlope[nt];
                    Fraction steepCanyonSlopeMin = Fraction.Of(0.100);
                    bool isSteepNarrowCreek = ntQ < RiverBaseQM3PerSec && ntSlope.RiseOverRun() > steepCanyonSlopeMin;
                    Meter creekLateralPad = (ntQ >= RiverBaseQM3PerSec && ntSlope.RiseOverRun() <= gentleSlopeMax)
                        ? riverBankPad
                        : (isSteepNarrowCreek ? M1_5 : M4_0);
                    bool inCreekBankfullCorridor = ntCreekOrLarger && (dThalweg <= ntHalfW + creekLateralPad || gentleHydroConnected[c]);
                    bool validRillTrough = !ntCreekOrLarger && dThalweg <= reach
                        && (inLake || dThalweg <= rillTightReach || (rawD > Meter.Zero && rawD <= Meter.Min(maxOpenDepth, M0_30)));
                    if (isTh || inCreekBankfullCorridor || validRillTrough)
                    {
                        cellWy = (!isTh && !inLake && isSteepNarrowCreek)
                            ? Meter.Min(candCellWy, zs + maxOpenDepth)
                            : candCellWy;
                        cellQ = ntQ;
                        cellHalfW = isTh ? thalwegWidth[c] * F0_5 : ntHalfW;
                        cellFx = isTh ? thalwegDirX[c] : thalwegDirX[nt];
                        cellFz = isTh ? thalwegDirZ[c] : thalwegDirZ[nt];
                        cellSpd = isTh ? thalwegSpeed[c] : thalwegSpeed[nt];
                        cellSlp = isTh ? thalwegSlope[c] : thalwegSlope[nt];
                        cellFr = isTh ? thalwegFroude[c] : thalwegFroude[nt];

                        Meter d = cellWy - zs;
                        if (isTh || d > Meter.Zero)
                        {
                            cellDepth = Meter.Max(isTh ? M0_01 : Meter.Zero, d);
                            cellWet = Fraction.One;
                        }
                        else
                        {
                            Meter dh = zs - cellWy;
                            cellWet = ((Fraction.One - ModelMath.SmoothStep(Meter.Zero, M0_85, dh))
                                * (Fraction.One - ModelMath.SmoothStep(Meter.Zero, M2_2, dWater))
                                * MaxDryBankWetnessFrac).LimitTo(Fraction.Zero, MaxDryBankWetnessFrac);
                        }
                    }
                    else if (dWater < M2_5)
                    {
                        Meter dh = Meter.Max(Meter.Zero, zs - thalwegWaterY[nt]);
                        cellWet = ((Fraction.One - ModelMath.SmoothStep(Meter.Zero, M0_85, dh))
                            * (Fraction.One - ModelMath.SmoothStep(Meter.Zero, M2_5, dWater))
                            * MaxDryBankWetnessFrac).LimitTo(Fraction.Zero, MaxDryBankWetnessFrac);
                    }
                }

                Fraction corridorMask = nt >= 0
                    ? Fraction.One - ModelMath.SmoothStep(
                        Meter.Max(M4_0, ntHalfW + M2_5),
                        Meter.Max(M8_0, ntHalfW + M6_0),
                        dThalweg)
                    : Fraction.Zero;
                if (nt >= 0 && qEff[nt] >= CreekBaseQM3PerSec && rawCarve[c] >= M0_50 && dThalweg < M9_5 && zs <= thalwegWaterY[nt] + M0_55)
                {
                    Fraction benchMask = Fraction.One - ModelMath.SmoothStep(M8_0, M9_5, dThalweg);
                    corridorMask = Fraction.Max(corridorMask, benchMask);
                }
                if (cellWet > Fraction.Of(0.05)) corridorMask = Fraction.Max(corridorMask, Fraction.One);
                outCarve[c] = rawCarve[c] * corridorMask;

                outQ[c] = cellQ;
                outWaterY[c] = cellWy;
                outDepth[c] = cellDepth;
                outHalfW[c] = cellHalfW;
                outDirX[c] = cellFx;
                outDirZ[c] = cellFz;
                outWet[c] = cellWet;
                outSpeed[c] = cellSpd;
                outSlope[c] = cellSlp;
                outFroude[c] = cellFr;
            });

            return new MacroFlowTile(
                originX, originZ, dx, gridW,
                cellToCorr,
                zSurf, outQ, outWaterY, outDepth, outHalfW,
                outDirX, outDirZ, outWet, outCarve, outDistW,
                outSpeed, outSlope, outFroude,
                outIsThalweg, outIsLocalTarn, buckets,
                originX, originZ, maxX, maxZ, carveSig, carveRev);
        }

        private Meter CornerSurface(LocalFluvialErosionField owner, int gx, int gz, out int corrIdx)
        {
            corrIdx = _cellToCorr[gz * _gridW + gx];
            if (corrIdx >= 0) return _zSurf[corrIdx];
            Meter wx = _originX + _dx * (Fraction.Of(gx) + F0_5);
            Meter wz = _originZ + _dx * (Fraction.Of(gz) + F0_5);
            return owner.SampleStage1ErodedMeters(wx, wz);
        }

        private void GetThalwegAwareTriangle(
            LocalFluvialErosionField owner, Meter wx, Meter wz,
            out Meter zA, out Meter zB, out Meter zC,
            out int ca, out int cb, out int cc,
            out Fraction ba, out Fraction bb, out Fraction bc,
            out int c00, out int c10, out int c01, out int c11,
            out Fraction tx, out Fraction tz,
            out bool hasDiagonalThalwegFlip)
        {
            Fraction fx = (wx - _originX) / _dx - F0_5;
            Fraction fz = (wz - _originZ) / _dx - F0_5;
            int x0 = Math.Clamp(fx.FloorToInt(), 0, _gridW - 2);
            int z0 = Math.Clamp(fz.FloorToInt(), 0, _gridW - 2);
            tx = (fx - Fraction.Of(x0)).Limit01();
            tz = (fz - Fraction.Of(z0)).Limit01();

            Meter z00 = CornerSurface(owner, x0, z0, out c00);
            Meter z10 = CornerSurface(owner, x0 + 1, z0, out c10);
            Meter z01 = CornerSurface(owner, x0, z0 + 1, out c01);
            Meter z11 = CornerSurface(owner, x0 + 1, z0 + 1, out c11);

            bool th0011 = c00 >= 0 && c11 >= 0 && _isThalweg[c00] != 0 && _isThalweg[c11] != 0;
            bool th1001 = c10 >= 0 && c01 >= 0 && _isThalweg[c10] != 0 && _isThalweg[c01] != 0;
            hasDiagonalThalwegFlip = th0011 != th1001;
            bool diag00To11;
            if (hasDiagonalThalwegFlip)
            {
                diag00To11 = th0011;
            }
            else
            {
                Meter mAD = Meter.Max(z00, z11);
                Meter mBC = Meter.Max(z10, z01);
                diag00To11 = mAD != mBC ? (mAD < mBC) : ((z00 + z11) <= (z10 + z01));
            }

            if (diag00To11)
            {
                if (tx >= tz)
                {
                    zA = z00; zB = z10; zC = z11;
                    ca = c00; cb = c10; cc = c11;
                    ba = Fraction.One - tx; bb = tx - tz; bc = tz;
                }
                else
                {
                    zA = z00; zB = z11; zC = z01;
                    ca = c00; cb = c11; cc = c01;
                    ba = Fraction.One - tz; bb = tx; bc = tz - tx;
                }
            }
            else
            {
                if (tx + tz <= Fraction.One)
                {
                    zA = z00; zB = z10; zC = z01;
                    ca = c00; cb = c10; cc = c01;
                    ba = Fraction.One - tx - tz; bb = tx; bc = tz;
                }
                else
                {
                    zA = z10; zB = z11; zC = z01;
                    ca = c10; cb = c11; cc = c01;
                    ba = Fraction.One - tz; bb = tx + tz - Fraction.One; bc = Fraction.One - tx;
                }
            }
        }

        public Meter SampleSurfaceOnly(LocalFluvialErosionField owner, Meter xMeters, Meter zMeters)
        {
            if (IsDry)
                return owner.SampleStage1ErodedMeters(xMeters, zMeters);
            GetThalwegAwareTriangle(owner, xMeters, zMeters,
                out Meter zA, out Meter zB, out Meter zC,
                out _, out _, out _, out Fraction ba, out Fraction bb, out Fraction bc,
                out _, out _, out _, out _, out _, out _, out bool hasDiagonalThalwegFlip);
            if (!hasDiagonalThalwegFlip)
                return owner.SampleStage1ErodedMeters(xMeters, zMeters);
            return Meter.Max(MinElevMeters, Meter.Meters(zA.Meters() * ba + zB.Meters() * bb + zC.Meters() * bc));
        }

        private static void ComputeLiveStageShiftAndHydraulics(
            DischargeM3PerSec qRef,
            ChannelSlope slope,
            Fraction flowScaleFrac,
            out Meter stageDeltaMeters,
            out DischargeM3PerSec qLive,
            out Meter halfWidthLive,
            out Meter centerDepthLive,
            out SpeedMps speedLive,
            out FroudeNumber froudeLive)
        {
            Fraction scale = flowScaleFrac.LimitTo(MinFlowScaleFrac, MaxFlowScaleFrac);
            ChannelSlope hydSlope = ChannelSlope.Max(MinHydSlope, slope);
            qLive = qRef * scale;
            HydrologyField.SolveOpenChannelHydraulics(
                qRef, hydSlope,
                out _, out _, out Meter hCenterRef, out _, out _, out _);
            HydrologyField.SolveOpenChannelHydraulics(
                qLive, hydSlope,
                out Meter wLive, out _, out centerDepthLive, out speedLive, out _, out froudeLive);
            stageDeltaMeters = centerDepthLive - hCenterRef;
            halfWidthLive = Meter.Max(MinChannelWidthMeters * F0_5, wLive * F0_5);
        }

        private static SpeedMps TaperShallowBankSpeed(
            SpeedMps channelSpeedMps,
            Meter localDepthMeters,
            Meter referenceChannelDepthMeters)
        {
            if (channelSpeedMps <= SpeedMps.Zero || localDepthMeters <= Meter.Zero)
                return SpeedMps.Zero;

            Meter fullSpeedDepth = Meter.Max(M0_05, referenceChannelDepthMeters * Fraction.Of(0.55));
            if (localDepthMeters >= fullSpeedDepth)
                return channelSpeedMps;

            Fraction depthRatio = (localDepthMeters / fullSpeedDepth).Limit01();
            return channelSpeedMps * depthRatio.Pow(TwoThirdsFrac);
        }

        public LocalFluvialSample Sample(LocalFluvialErosionField owner, Meter xMeters, Meter zMeters)
            => Sample(owner, xMeters, zMeters, Fraction.One);

        public LocalFluvialSample Sample(LocalFluvialErosionField owner, Meter xMeters, Meter zMeters, Fraction watershedFlowScaleFrac)
        {
            if (IsDry)
            {
                Meter surf = owner.SampleStage1ErodedMeters(xMeters, zMeters);
                return new LocalFluvialSample(
                    surf, Meter.Zero, Meter.Max(MinBedrockElevMeters, surf),
                    DischargeM3PerSec.Zero, surf, Meter.Zero, Meter.Zero,
                    Fraction.Zero, Fraction.Zero, Fraction.Zero, Meter.Zero, M100_0,
                    SpeedMps.Zero, ChannelSlope.Zero, FroudeNumber.Zero,
                    MinD50Meters, Fraction.One, Fraction.Zero);
            }

            GetThalwegAwareTriangle(owner, xMeters, zMeters,
                out Meter zA, out Meter zB, out Meter zC,
                out int ca, out int cb, out int cc, out Fraction ba, out Fraction bb, out Fraction bc,
                out int c00, out int c10, out int c01, out int c11, out Fraction tx, out Fraction tz,
                out bool hasDiagonalThalwegFlip);
            if (c00 < 0 && c10 < 0 && c01 < 0 && c11 < 0)
            {
                Meter surf = owner.SampleStage1ErodedMeters(xMeters, zMeters);
                return new LocalFluvialSample(
                    surf, Meter.Zero, Meter.Max(MinBedrockElevMeters, surf),
                    DischargeM3PerSec.Zero, surf, Meter.Zero, Meter.Zero,
                    Fraction.Zero, Fraction.Zero, Fraction.Zero, Meter.Zero, M100_0,
                    SpeedMps.Zero, ChannelSlope.Zero, FroudeNumber.Zero,
                    MinD50Meters, Fraction.One, Fraction.Zero);
            }

            Meter zSurf = hasDiagonalThalwegFlip
                ? Meter.Max(MinElevMeters, Meter.Meters(zA.Meters() * ba + zB.Meters() * bb + zC.Meters() * bc))
                : owner.SampleStage1ErodedMeters(xMeters, zMeters);
            Fraction wet = ((ca >= 0 ? _wet[ca] : Fraction.Zero) * ba + (cb >= 0 ? _wet[cb] : Fraction.Zero) * bb + (cc >= 0 ? _wet[cc] : Fraction.Zero) * bc).Limit01();
            Meter carve = Meter.Max(Meter.Zero, Meter.Meters((ca >= 0 ? _carve[ca].Meters() : Fraction.Zero) * ba + (cb >= 0 ? _carve[cb].Meters() : Fraction.Zero) * bb + (cc >= 0 ? _carve[cc].Meters() : Fraction.Zero) * bc));
            Meter distW = Meter.Max(Meter.Zero, Meter.Meters((ca >= 0 ? _distW[ca].Meters() : M100_0.Meters()) * ba + (cb >= 0 ? _distW[cb].Meters() : M100_0.Meters()) * bb + (cc >= 0 ? _distW[cc].Meters() : M100_0.Meters()) * bc));

            Fraction clampedFlowScale = watershedFlowScaleFrac.LimitTo(MinFlowScaleFrac, MaxFlowScaleFrac);
            bool hasLiveFlowScale = (clampedFlowScale - Fraction.One).Abs() > FlowScaleUnityEpsFrac;

            Fraction invTx = Fraction.One - tx;
            Fraction invTz = Fraction.One - tz;
            Fraction sumW = Fraction.Zero, wySum = Fraction.Zero, qSum = Fraction.Zero, hwSum = Fraction.Zero;
            Fraction spdSum = Fraction.Zero, slpSum = Fraction.Zero, frSum = Fraction.Zero, fxSum = Fraction.Zero, fzSum = Fraction.Zero;
            AccumulateCornerThalweg(c00, invTx * invTz, ref sumW, ref wySum, ref qSum, ref hwSum, ref spdSum, ref slpSum, ref frSum, ref fxSum, ref fzSum);
            AccumulateCornerThalweg(c10, tx * invTz, ref sumW, ref wySum, ref qSum, ref hwSum, ref spdSum, ref slpSum, ref frSum, ref fxSum, ref fzSum);
            AccumulateCornerThalweg(c01, invTx * tz, ref sumW, ref wySum, ref qSum, ref hwSum, ref spdSum, ref slpSum, ref frSum, ref fxSum, ref fzSum);
            AccumulateCornerThalweg(c11, tx * tz, ref sumW, ref wySum, ref qSum, ref hwSum, ref spdSum, ref slpSum, ref frSum, ref fxSum, ref fzSum);

            Meter waterY = zSurf;
            Meter depth = Meter.Zero;
            DischargeM3PerSec q = DischargeM3PerSec.Zero;
            Meter halfW = Meter.Zero;
            SpeedMps spd = SpeedMps.Zero;
            ChannelSlope slp = ChannelSlope.Zero;
            FroudeNumber fr = FroudeNumber.Zero;
            Fraction fx = Fraction.Zero;
            Fraction fz = Fraction.Zero;

            bool isPond = false;
            Meter maxHydDepth = Meter.Zero;
            if (c00 >= 0 && _isThalweg[c00] != 0 && _depth[c00] > maxHydDepth) maxHydDepth = _depth[c00];
            if (c10 >= 0 && _isThalweg[c10] != 0 && _depth[c10] > maxHydDepth) maxHydDepth = _depth[c10];
            if (c01 >= 0 && _isThalweg[c01] != 0 && _depth[c01] > maxHydDepth) maxHydDepth = _depth[c01];
            if (c11 >= 0 && _isThalweg[c11] != 0 && _depth[c11] > maxHydDepth) maxHydDepth = _depth[c11];
            if (sumW > F1e_6)
            {
                Meter rawCandWy = Meter.Meters(wySum / sumW);
                Meter candWy = rawCandWy;
                Meter candHalfW = Meter.Meters(hwSum / sumW);
                Fraction pondWeight = (c00 >= 0 && _isLocalTarn[c00] != 0 ? invTx * invTz : Fraction.Zero)
                    + (c10 >= 0 && _isLocalTarn[c10] != 0 ? tx * invTz : Fraction.Zero)
                    + (c01 >= 0 && _isLocalTarn[c01] != 0 ? invTx * tz : Fraction.Zero)
                    + (c11 >= 0 && _isLocalTarn[c11] != 0 ? tx * tz : Fraction.Zero);
                bool pondHere = pondWeight >= F0_5 * sumW;
                DischargeM3PerSec candQ = DischargeM3PerSec.M3PerSec(qSum / sumW);
                ChannelSlope candSlp = ChannelSlope.Ratio(slpSum / sumW);
                SpeedMps candSpd = SpeedMps.Mps(spdSum / sumW);
                FroudeNumber candFr = FroudeNumber.Of(frSum / sumW);

                if (!pondHere)
                {
                    if (hasLiveFlowScale && candQ > DischargeM3PerSec.Zero)
                    {
                        ComputeLiveStageShiftAndHydraulics(
                            candQ, candSlp, clampedFlowScale,
                            out Meter stageDelta, out candQ, out candHalfW, out _, out candSpd, out candFr);
                        rawCandWy = rawCandWy + stageDelta;
                        candWy = rawCandWy;
                        maxHydDepth = Meter.Max(M0_02, maxHydDepth + stageDelta);
                    }
                    candWy = Meter.Min(candWy, zSurf + maxHydDepth);
                }

                Meter rawCandDepth = rawCandWy - zSurf;
                Meter candDepth = candWy - zSurf;
                bool withinLateral;
                if (pondHere)
                {
                    withinLateral = true;
                }
                else if (candQ >= CreekBaseQM3PerSec)
                {
                    Meter lateralPad = candSlp.RiseOverRun() <= Fraction.Of(0.020)
                        ? (candQ >= RiverBaseQM3PerSec ? Meter.Create(42.0) : Meter.Create(14.0))
                        : ((candQ < RiverBaseQM3PerSec && candSlp.RiseOverRun() > Fraction.Of(0.100)) ? M1_5 : M4_0);
                    withinLateral = distW <= (candDepth > Meter.Zero ? candHalfW + lateralPad : Meter.Max(M0_75, candHalfW) + M0_85);
                }
                else
                {
                    Meter rillTight = Meter.Max(M0_55, candHalfW + M0_35);
                    Meter rillWide = Meter.Max(M0_75, candHalfW) + M0_85;
                    withinLateral = distW <= rillTight
                        || (distW <= rillWide && rawCandDepth <= Meter.Min(maxHydDepth, M0_30));
                }
                if (candDepth > Meter.Zero && withinLateral)
                {
                    waterY = candWy;
                    depth = candDepth;
                    q = candQ;
                    halfW = candHalfW;
                    slp = candSlp;
                    spd = pondHere ? SpeedMps.Zero : TaperShallowBankSpeed(candSpd, candDepth, maxHydDepth);
                    fr = candFr;
                    Fraction dfx = fxSum / sumW;
                    Fraction dfz = fzSum / sumW;
                    Fraction dlen = (dfx * dfx + dfz * dfz).Sqrt();
                    if (dlen > F1e_6) { fx = dfx / dlen; fz = dfz / dlen; }
                    wet = Fraction.One;
                    isPond = pondHere;
                }
                else
                {
                    halfW = candHalfW;
                    wet = Fraction.Min(wet, MaxDryBankWetnessFrac);
                }
            }

            // If a tiny bank rill thalweg corner failed lateral reach, fall back to the full corridor corners
            // so adjacent rills never punch dry holes inside an active river channel.
            if (depth <= Meter.Zero)
            {
                int cNear = ba >= bb ? (ba >= bc ? ca : cc) : (bb >= bc ? cb : cc);
                Fraction cSumW = Fraction.Zero, cWySum = Fraction.Zero, cQSum = Fraction.Zero, cHwSum = Fraction.Zero;
                Fraction cSpdSum = Fraction.Zero, cSlpSum = Fraction.Zero, cFrSum = Fraction.Zero, cFxSum = Fraction.Zero, cFzSum = Fraction.Zero;
                AccumulateCornerCorridor(c00, invTx * invTz, ref cSumW, ref cWySum, ref cQSum, ref cHwSum, ref cSpdSum, ref cSlpSum, ref cFrSum, ref cFxSum, ref cFzSum);
                AccumulateCornerCorridor(c10, tx * invTz, ref cSumW, ref cWySum, ref cQSum, ref cHwSum, ref cSpdSum, ref cSlpSum, ref cFrSum, ref cFxSum, ref cFzSum);
                AccumulateCornerCorridor(c01, invTx * tz, ref cSumW, ref cWySum, ref cQSum, ref cHwSum, ref cSpdSum, ref cSlpSum, ref cFrSum, ref cFxSum, ref cFzSum);
                AccumulateCornerCorridor(c11, tx * tz, ref cSumW, ref cWySum, ref cQSum, ref cHwSum, ref cSpdSum, ref cSlpSum, ref cFrSum, ref cFxSum, ref cFzSum);

                bool cNearActive = cNear >= 0 && _q[cNear] > DischargeM3PerSec.Zero
                    && (_depth[cNear] > Meter.Zero || (hasLiveFlowScale && clampedFlowScale > Fraction.One));
                bool anyGentleRiverCornerWet = cSumW > F1e_6
                    && DischargeM3PerSec.M3PerSec(cQSum / cSumW) >= RiverBaseQM3PerSec
                    && (cSlpSum / cSumW) <= Fraction.Of(0.020)
                    && ((c00 >= 0 && _depth[c00] > Meter.Zero)
                        || (c10 >= 0 && _depth[c10] > Meter.Zero)
                        || (c01 >= 0 && _depth[c01] > Meter.Zero)
                        || (c11 >= 0 && _depth[c11] > Meter.Zero)
                        || (hasLiveFlowScale && clampedFlowScale > Fraction.One));
                if (cNearActive || anyGentleRiverCornerWet)
                {
                    Meter candWy = cSumW > F1e_6 ? Meter.Meters(cWySum / cSumW) : _waterY[cNear];
                    Fraction nearPondWeight = (c00 >= 0 && _isLocalTarn[c00] != 0 ? invTx * invTz : Fraction.Zero)
                        + (c10 >= 0 && _isLocalTarn[c10] != 0 ? tx * invTz : Fraction.Zero)
                        + (c01 >= 0 && _isLocalTarn[c01] != 0 ? invTx * tz : Fraction.Zero)
                        + (c11 >= 0 && _isLocalTarn[c11] != 0 ? tx * tz : Fraction.Zero);
                    bool nearPond = cSumW > F1e_6 ? (nearPondWeight >= F0_5 * cSumW) : (_isLocalTarn[cNear] != 0);
                    DischargeM3PerSec candQ = cSumW > F1e_6 ? DischargeM3PerSec.M3PerSec(cQSum / cSumW) : _q[cNear];
                    Meter candHalfW = cSumW > F1e_6 ? Meter.Meters(cHwSum / cSumW) : _halfW[cNear];
                    SpeedMps candSpd = cSumW > F1e_6 ? SpeedMps.Mps(cSpdSum / cSumW) : _speed[cNear];
                    ChannelSlope candSlp = cSumW > F1e_6 ? ChannelSlope.Ratio(cSlpSum / cSumW) : _slope[cNear];
                    FroudeNumber candFr = cSumW > F1e_6 ? FroudeNumber.Of(cFrSum / cSumW) : _froude[cNear];

                    Meter candCenterDepth = cNear >= 0 ? _depth[cNear] : Meter.Zero;
                    if (c00 >= 0 && _depth[c00] > candCenterDepth) candCenterDepth = _depth[c00];
                    if (c10 >= 0 && _depth[c10] > candCenterDepth) candCenterDepth = _depth[c10];
                    if (c01 >= 0 && _depth[c01] > candCenterDepth) candCenterDepth = _depth[c01];
                    if (c11 >= 0 && _depth[c11] > candCenterDepth) candCenterDepth = _depth[c11];

                    if (!nearPond && hasLiveFlowScale)
                    {
                        ComputeLiveStageShiftAndHydraulics(
                            candQ, candSlp, clampedFlowScale,
                            out Meter stageDelta, out candQ, out candHalfW, out candCenterDepth, out candSpd, out candFr);
                        candWy = candWy + stageDelta;
                    }

                    Meter candDepth = candWy - zSurf;
                    bool nearCreek = candQ >= CreekBaseQM3PerSec;
                    Meter nearPad = (nearCreek && candSlp.RiseOverRun() <= Fraction.Of(0.020))
                        ? ((candQ >= RiverBaseQM3PerSec || (cNear >= 0 && _depth[cNear] > Meter.Zero)) ? Meter.Create(42.0) : Meter.Create(14.0))
                        : M4_0;
                    Meter nearWide = candDepth > Meter.Zero
                        ? candHalfW + nearPad
                        : Meter.Max(M0_75, candHalfW) + M0_85;
                    Meter nearTight = Meter.Max(M0_55, candHalfW + M0_35);
                    bool nearOk = nearPond
                        || (nearCreek && distW <= nearWide)
                        || (!nearCreek && (distW <= nearTight || (distW <= nearWide && candDepth <= M0_30)));
                    if (candDepth > Meter.Zero && nearOk)
                    {
                        waterY = candWy;
                        depth = candDepth;
                        q = candQ;
                        halfW = candHalfW;
                        slp = candSlp;
                        Meter refD = Meter.Max(candCenterDepth, candDepth);
                        spd = nearPond ? SpeedMps.Zero : TaperShallowBankSpeed(candSpd, candDepth, refD);
                        fr = candFr;
                        if (cSumW > F1e_6)
                        {
                            Fraction dfx = cFxSum / cSumW;
                            Fraction dfz = cFzSum / cSumW;
                            Fraction dlen = (dfx * dfx + dfz * dfz).Sqrt();
                            if (dlen > F1e_6) { fx = dfx / dlen; fz = dfz / dlen; }
                        }
                        else
                        {
                            fx = _dirX[cNear];
                            fz = _dirZ[cNear];
                        }
                        wet = Fraction.One;
                        isPond = nearPond;
                    }
                    else
                    {
                        if (hasLiveFlowScale && candDepth <= Meter.Zero && distW <= candHalfW + nearPad)
                        {
                            Meter dh = zSurf - candWy;
                            if (dh < M0_35)
                            {
                                Fraction liveCapillaryWet = (Fraction.One - ModelMath.SmoothStep(Meter.Zero, M0_35, dh)) * MaxDryBankWetnessFrac;
                                if (liveCapillaryWet > wet) wet = liveCapillaryWet;
                            }
                        }
                        wet = Fraction.Min(wet, MaxDryBankWetnessFrac);
                    }
                }
                else
                {
                    wet = Fraction.Min(wet, MaxDryBankWetnessFrac);
                }
            }

            return new LocalFluvialSample(
                zSurf, Meter.Zero, Meter.Max(MinBedrockElevMeters, zSurf), q, waterY, depth, halfW,
                fx, fz, wet, carve, distW, spd, slp, fr,
                MinD50Meters, Fraction.One, Fraction.Zero, isPond);
        }

        private void AccumulateCornerThalweg(
            int cIdx, Fraction b,
            ref Fraction sumW, ref Fraction wySum, ref Fraction qSum, ref Fraction hwSum,
            ref Fraction spdSum, ref Fraction slpSum, ref Fraction frSum, ref Fraction fxSum, ref Fraction fzSum)
        {
            if (cIdx < 0 || _isThalweg[cIdx] == 0 || b <= Fraction.Zero) return;
            sumW += b;
            wySum += _waterY[cIdx].Meters() * b;
            qSum += _q[cIdx].CubicMetersPerSec() * b;
            hwSum += _halfW[cIdx].Meters() * b;
            spdSum += _speed[cIdx].Mps() * b;
            slpSum += _slope[cIdx].RiseOverRun() * b;
            frSum += _froude[cIdx].Number() * b;
            fxSum += _dirX[cIdx] * b;
            fzSum += _dirZ[cIdx] * b;
        }

        private void AccumulateCornerCorridor(
            int cIdx, Fraction b,
            ref Fraction sumW, ref Fraction wySum, ref Fraction qSum, ref Fraction hwSum,
            ref Fraction spdSum, ref Fraction slpSum, ref Fraction frSum, ref Fraction fxSum, ref Fraction fzSum)
        {
            if (cIdx < 0 || _q[cIdx] <= DischargeM3PerSec.Zero || b <= Fraction.Zero) return;
            sumW += b;
            wySum += _waterY[cIdx].Meters() * b;
            qSum += _q[cIdx].CubicMetersPerSec() * b;
            hwSum += _halfW[cIdx].Meters() * b;
            spdSum += _speed[cIdx].Mps() * b;
            slpSum += _slope[cIdx].RiseOverRun() * b;
            frSum += _froude[cIdx].Number() * b;
            fxSum += _dirX[cIdx] * b;
            fzSum += _dirZ[cIdx] * b;
        }

        private static readonly int[] SqDistToCellMm = BuildSqDistToCellMm();

        private static int[] BuildSqDistToCellMm()
        {
            const int maxSq = 2500; // up to 50 cells (100 m)
            var lut = new int[maxSq + 1];
            Fraction f2000 = Fraction.Of(2000.0);
            for (int d2 = 0; d2 <= maxSq; d2++)
                lut[d2] = (int)(Fraction.Of(d2).Sqrt() * f2000).RoundToLong();
            return lut;
        }

        private static void ComputeCorridorThalwegEdt(
            bool[] isThalweg, Meter[] thalwegWidth, DischargeM3PerSec[] qEff, Meter[] thalwegWaterY,
            Meter[] thalwegCenterDepth, ChannelSlope[] thalwegSlope, Meter[] zSurf, Meter[] rawCarve,
            int[] corrGx, int[] corrGz, int[] cellToCorr, int gridW, Meter cellSize,
            int[] nearestIdx, Meter[] distMeters)
        {
            int corrCount = isThalweg.Length;
            const int infMm = 1_000_000_000;
            const int maxCreekEdgeMm = 16_000;
            const int maxRiverEdgeMm = 42_000;
            Meter maxHydroFloatM = Meter.Create(0.20);
            Fraction gentleSlopeMax = Fraction.Of(0.020);
            int[] lut = SqDistToCellMm;
            int lutMaxSq = lut.Length - 1;
            Fraction halfWidthToMm = Fraction.Of(500.0);
            var halfWMm = new int[corrCount];
            var srcMaxEdgeMm = new int[corrCount];
            var srcIsRiver = new bool[corrCount];
            var bestEdgeMm = new int[corrCount];
            var bestDistMm = new int[corrCount];
            var bestIsSubmergedRiver = new bool[corrCount];
            var seedC = new int[corrCount];
            var queue = new Queue<int>(Math.Max(64, corrCount / 8));

            for (int c = 0; c < corrCount; c++)
            {
                if (isThalweg[c])
                {
                    int hwMm = (int)(thalwegWidth[c].Meters() * halfWidthToMm).RoundToLong();
                    halfWMm[c] = hwMm;
                    srcIsRiver[c] = qEff[c] >= RiverBaseQM3PerSec;
                    bool isBackwaterBasin = qEff[c] >= CreekBaseQM3PerSec
                        && thalwegWaterY[c] > zSurf[c] + rawCarve[c] + M0_35;
                    srcMaxEdgeMm[c] = (srcIsRiver[c] || isBackwaterBasin) ? maxRiverEdgeMm : maxCreekEdgeMm;
                    bestEdgeMm[c] = -hwMm;
                    bestDistMm[c] = 0;
                    bestIsSubmergedRiver[c] = srcIsRiver[c];
                    nearestIdx[c] = c;
                    seedC[c] = c;
                    queue.Enqueue(c);
                }
                else
                {
                    bestEdgeMm[c] = infMm;
                    bestDistMm[c] = -1;
                    nearestIdx[c] = -1;
                    seedC[c] = -1;
                }
            }

            // Rank corridor cells by Euclidean distance for creeks/rills, while giving genuinely carved
            // submerged rivers (zSurf < srcWy <= rawPlusMacro + 0.20 m) priority by wetted-edge distance
            // so wide braided rivers never have bank rills punch dry holes inside their own carved channel.
            while (queue.Count > 0)
            {
                int cur = queue.Dequeue();
                int src = seedC[cur];
                int sx = corrGx[src];
                int sz = corrGz[src];
                int srcHw = halfWMm[src];
                int srcMaxE = srcMaxEdgeMm[src];
                bool isRiver = srcIsRiver[src];
                Meter srcWy = thalwegWaterY[src];
                int cx = corrGx[cur];
                int cz = corrGz[cur];
                for (int d = 0; d < 8; d++)
                {
                    int nx = cx + Dx8[d];
                    int nz = cz + Dz8[d];
                    if ((uint)nx >= (uint)gridW || (uint)nz >= (uint)gridW) continue;
                    int nb = cellToCorr[nz * gridW + nx];
                    if (nb < 0 || isThalweg[nb]) continue;
                    int dx0 = nx - sx;
                    int dz0 = nz - sz;
                    int d2 = dx0 * dx0 + dz0 * dz0;
                    if (d2 > lutMaxSq) continue;
                    int dThMm = lut[d2];
                    int edgeMm = isRiver ? (dThMm - srcHw) : dThMm;
                    if (edgeMm > srcMaxE) continue;

                    bool subRiver = isRiver
                        && zSurf[nb] < srcWy
                        && (srcWy <= zSurf[nb] + rawCarve[nb] + maxHydroFloatM
                            || (thalwegSlope[src].RiseOverRun() <= gentleSlopeMax
                                && zSurf[nb] >= zSurf[src] - M0_50
                                && srcWy <= zSurf[nb] + thalwegCenterDepth[src] + maxHydroFloatM));
                    bool prevSubRiver = bestIsSubmergedRiver[nb];
                    bool better = (subRiver && !prevSubRiver)
                        || (subRiver == prevSubRiver && edgeMm < bestEdgeMm[nb]);
                    if (better)
                    {
                        bestEdgeMm[nb] = edgeMm;
                        bestDistMm[nb] = dThMm;
                        bestIsSubmergedRiver[nb] = subRiver;
                        seedC[nb] = src;
                        nearestIdx[nb] = src;
                        queue.Enqueue(nb);
                    }
                }
            }

            Fraction mmToMeters = Fraction.Of(0.001);
            for (int c = 0; c < corrCount; c++)
                distMeters[c] = bestDistMm[c] >= 0 ? Meter.Meters(Fraction.Of(bestDistMm[c]) * mmToMeters) : M100_0;
        }
    }
}
