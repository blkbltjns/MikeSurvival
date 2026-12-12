using System;
using System.Collections.Generic;
using System.Diagnostics;
using System.Runtime.CompilerServices;
using System.Threading.Tasks;

namespace MikeSurvival.Model;

/// <summary>
/// Single source of truth for all Stage B 2 m Holocene landscape-evolution physical constants
/// (Shobe et al. 2017 SPACE + Heimsath et al. 1997 differential weathering + Matsuoka 2001 frost cracking +
/// Roering et al. 1999 nonlinear hillslope creep &amp; 33 deg talus slumping).
/// Shared verbatim between Vulkan GPU <c>GpuStageBCompute</c> and <see cref="StageBSubBasinSolver.FinalizeFromSolvedFields"/>.
/// </summary>
public static class StageBPhysicsConstants
{
    public static readonly Meter CellSizeMeters = WorldGrid.L0Meters;
    public static readonly AreaM2 CellAreaM2 = WorldGrid.L0AreaM2;

    public const int ErosionSteps = 30;
    public const int WeatheringSteps = 10;
    public const int HillSubstepsPerWeatheringStep = 3;
    public const int HillSubstepsPerSpaceStep = 1;
    public const int CutbankSubstepsPerSpaceStep = 2;

    public static readonly WorldYears TotalYears = WorldYears.Years(Fraction.Of(10000.0));
    public static readonly WorldYears ErosionStepYears = TotalYears / Fraction.Of(ErosionSteps);
    public static readonly WorldYears WeatheringStepYears = TotalYears / Fraction.Of(WeatheringSteps);
    public static readonly WorldYears HillSubstepYears = ErosionStepYears / Fraction.Of(HillSubstepsPerSpaceStep);

    // Runoff & discharge scaling (Caine 1996; Wolman & Miller 1960)
    public static readonly SpeedMps BaseRunoffRateMps = SpeedMps.Mps(Fraction.Of(450.0e-9));
    public static readonly SpeedMps AlpineRunoffRateMps = SpeedMps.Mps(Fraction.Of(1040.0e-9));
    public static readonly Meter AlpineElevLowAslMeters = Meter.Create(3020.0);
    public static readonly Meter AlpineElevHighAslMeters = Meter.Create(3600.0);
    public static readonly Fraction BankfullFlowScaleFrac = Fraction.Of(1.85);
    public static readonly SpeedMps RefRunoffScaleMps = BaseRunoffRateMps * BankfullFlowScaleFrac;

    // SPACE two-layer fluvial incision & sediment transport (Shobe et al. 2017; Yuan et al. 2019)
    public static readonly ManningRoughness ManningN = ManningRoughness.Of(Fraction.Of(0.045));
    public static readonly Fraction CriticalShieldsTauStarFrac = Fraction.Of(0.045);
    public static readonly Fraction ShieldsRampTopMultFrac = Fraction.Of(1.45);
    public static readonly Fraction SedimentSpecificGravityMinusOneFrac = Fraction.Of(1.65);
    public static readonly Fraction GravityMps2Frac = Fraction.Of(9.80665);
    public static readonly DensityKgPerM3 RhoWaterKgPerM3 = DensityKgPerM3.KgPerM3(Fraction.Of(1000.0));
    public static readonly Fraction SubmergedRhoGFrac = RhoWaterKgPerM3.KgPerM3() * SedimentSpecificGravityMinusOneFrac * GravityMps2Frac;
    public static readonly ErodibilityPerYear SoilErodibilityKPerYear = ErodibilityPerYear.PerYear(Fraction.Of(7.8e-4));
    public static readonly ErodibilityPerYear BedrockErodibilityKPerYear = ErodibilityPerYear.PerYear(Fraction.Of(3.8e-7));
    public static readonly Meter AlluvialShieldScaleHStarMeters = Meter.Create(0.20);
    public static readonly Fraction SedimentDepositionRatioGFrac = Fraction.Of(0.21);
    public static readonly Fraction BedrockRetainedFrac = Fraction.Of(1.0 - 0.45);
    public static readonly Meter AlluvialFineD50Meters = Meter.Create(0.0021);
    public static readonly Meter CoverCapMeters = Meter.Create(2.0);
    public static readonly Fraction HeyThorneWidthCoeff = Fraction.Of(2.73);
    public static readonly DischargeM3PerSec MfdChannelQGate = DischargeM3PerSec.M3PerSec(Fraction.Of(0.015));

    // Bankfull-conveyance channel closure (Leopold & Wolman 1957; Williams 1978; Hey & Thorne 1986; Rickenmann & Recking 2011).
    // Scan radius for lateral bed cells within half a hydraulic-geometry width of a channel axis [D]
    // (cost bound: covers W/2 + dx/2 up to Q_bf ~ 120 m3/s at 2 m cells).
    public const int ChannelBedSearchRadiusCells = 8;

    // Heimsath (1997) soil production & Matsuoka (2001) frost cracking
    public static readonly Meter SoilProdP0PerYearMeters = Meter.Create(6.5e-5);
    public static readonly Meter SoilProdDepthScaleHStarMeters = Meter.Create(0.50);
    public static readonly Meter MaxWeatheringBedCutPerStepMeters = Meter.Create(0.12);
    public static readonly Meter FrostCrackLowAslMeters = Meter.Create(2800.0);
    public static readonly Meter FrostCrackPeakAslMeters = Meter.Create(3350.0);
    public static readonly Meter FrostCrackHighAslMeters = Meter.Create(3900.0);
    public static readonly Fraction FrostCrackPeakBoostFrac = Fraction.Of(0.55);
    public static readonly Fraction FrostCrackNorthBiasFrac = Fraction.Of(0.35);
    public static readonly Fraction FrostCrackHighTaperFrac = Fraction.Of(0.25);
    public static readonly Fraction MinLithWeathFactorFrac = Fraction.Of(0.12);
    public static readonly Fraction MaxLithWeathFactorFrac = Fraction.Of(3.50);
    public static readonly Fraction FractureWeathBoostFrac = Fraction.Of(1.20);
    public static readonly Fraction RockToSoilDensityRatioFrac = Fraction.Of(1.35);
    public static readonly Fraction GraniticBaseCdfFrac = Fraction.Of(0.24);
    public static readonly Fraction GraniticFractureCdfBoostFrac = Fraction.Of(0.14);

    // Structural lithology relief
    public static readonly Fraction RibBedrockLiftFrac = Fraction.Of(0.70);
    public static readonly Fraction RibSoilDisplaceFrac = Fraction.Of(0.70);
    public static readonly Meter MinRibRegolithMeters = Meter.Create(0.06);
    public static readonly Fraction FaultBedrockDipFrac = Fraction.Of(0.80);
    public static readonly Fraction LithReliefSlopeLowFrac = Fraction.Of(0.04);
    public static readonly Fraction LithReliefSlopeHighFrac = Fraction.Of(0.12);

    // Roering (1999) nonlinear hillslope creep, solifluction & talus slumping
    public static readonly DiffusivityM2PerYear BaseHillslopeDiffusivityM2PerYr = DiffusivityM2PerYear.M2PerYear(Fraction.Of(0.0022));
    public static readonly DiffusivityM2PerYear NorthAspectDiffusivityGainM2PerYr = DiffusivityM2PerYear.M2PerYear(Fraction.Of(0.0023));
    public static readonly DiffusivityM2PerYear SolifluctionDiffusivityGainM2PerYr = DiffusivityM2PerYear.M2PerYear(Fraction.Of(0.0050));
    public static readonly Meter SolifluctionLowAslMeters = Meter.Create(2850.0);
    public static readonly Meter SolifluctionHighAslMeters = Meter.Create(3650.0);
    public static readonly Fraction ReposeSlopeTanFrac = Fraction.Of(Math.Tan(32.0 * Math.PI / 180.0));
    public static readonly Fraction HillsideCriticalSlopeScSqFrac = Fraction.Of(Math.Tan(38.0 * Math.PI / 180.0) * Math.Tan(38.0 * Math.PI / 180.0));
    public static readonly Fraction HillsideReposeSlopeTanFrac = Fraction.Of(Math.Tan(33.0 * Math.PI / 180.0));
    public static readonly Fraction MaxHillRatioFrac = Fraction.Of(0.20);
    public static readonly Fraction MaxSlopeRatioSqFrac = Fraction.Of(0.88);
    public static readonly Fraction HillFluxCapFrac = Fraction.Of(0.20);
    public static readonly Fraction SlumpCapFrac = Fraction.Of(0.22);

    // Priority-Flood & open-channel hydraulics thresholds
    public static readonly Meter PriorityFloodEpsMeters = Meter.Create(1.0e-4);
    public static readonly DischargeM3PerSec MinRillBaseQM3PerSec = DischargeM3PerSec.M3PerSec(Fraction.Of(0.022));
    public static readonly DischargeM3PerSec CreekBaseQM3PerSec = DischargeM3PerSec.M3PerSec(Fraction.Of(0.10));
    public static readonly DischargeM3PerSec RiverBaseQM3PerSec = DischargeM3PerSec.M3PerSec(Fraction.Of(0.65));
    public static readonly Meter MinElevMeters = -VoronoiRockiesTerrain.DefaultValleyDatumAslMeters;
    public static readonly Meter MinBedrockElevMeters = -VoronoiRockiesTerrain.DefaultValleyDatumAslMeters;
    public static readonly Meter MinD50Meters = Meter.Create(0.001);
    public static readonly Meter MinChannelWidthMeters = Meter.Create(0.35);
    public static readonly Meter MinMeanDepthMeters = Meter.Create(0.02);
    public static readonly Meter MinSegmentLengthMeters = Meter.Create(0.05);
    public static readonly ChannelSlope MinHydSlope = ChannelSlope.Ratio(Fraction.Of(0.0015));
    public static readonly Fraction MaxDryBankWetnessFrac = Fraction.Of(0.48);
    public static readonly Fraction MinFlowScaleFrac = Fraction.Of(0.20);
    public static readonly Fraction MaxFlowScaleFrac = Fraction.Of(2.50);
    public static readonly Fraction FlowScaleUnityEpsFrac = Fraction.Of(1.0e-4);
}

/// <summary>
/// Compute backend contract for solving continuous 2 m Stage B landscape evolution over a natural
/// ridgeline-bounded sub-basin (implemented by Vulkan GPU <c>GpuStageBCompute</c> in Godot and by
/// lightweight synthetic test backends in headless tests).
/// </summary>
public interface IStageBSubBasinCompute
{
    string BackendName { get; }
    StageBSubBasinOutput SolveSubBasin(StageBSubBasinInput input);
}

/// <summary>
/// Immutable input bundle specifying one natural sub-basin and its upstream bankfull inflows
/// for continuous 2 m Stage B solving.
/// </summary>
public sealed class StageBSubBasinInput
{
    public UnifiedSubBasinDescriptor Basin { get; }
    public VoronoiRockiesTerrain Voronoi { get; }
    public RockiesGeologyField Geology { get; }
    public Meter ValleyDatumAslMeters { get; }
    public IReadOnlyDictionary<UnifiedSubBasinId, DischargeM3PerSec> UpstreamBankfullOutflows { get; }

    public StageBSubBasinInput(
        UnifiedSubBasinDescriptor basin,
        VoronoiRockiesTerrain voronoi,
        RockiesGeologyField geology,
        Meter valleyDatumAslMeters,
        IReadOnlyDictionary<UnifiedSubBasinId, DischargeM3PerSec>? upstreamBankfullOutflows = null)
    {
        Basin = basin ?? throw new ArgumentNullException(nameof(basin));
        Voronoi = voronoi ?? throw new ArgumentNullException(nameof(voronoi));
        Geology = geology ?? throw new ArgumentNullException(nameof(geology));
        ValleyDatumAslMeters = valleyDatumAslMeters;
        UpstreamBankfullOutflows = upstreamBankfullOutflows ?? EmptyOutflows;
    }

    private static readonly IReadOnlyDictionary<UnifiedSubBasinId, DischargeM3PerSec> EmptyOutflows =
        new Dictionary<UnifiedSubBasinId, DischargeM3PerSec>();
}

/// <summary>
/// Telemetry returned by <see cref="StageBCoverageManager.StepLazyL6ToL8Expansion"/> reporting
/// current L6 floor and L8 background expansion completion counts.
/// </summary>
public readonly struct StageBCoverageStatus
{
    public int SolvedL6Count { get; }
    public int TotalL6Count { get; }
    public int SolvedL8Count { get; }
    public int TotalL8Count { get; }
    public int SolvedThisCall { get; }

    public bool IsL6Complete => TotalL6Count > 0 && SolvedL6Count >= TotalL6Count;
    public bool IsL8Complete => TotalL8Count > 0 && SolvedL8Count >= TotalL8Count;

    public StageBCoverageStatus(
        int solvedL6Count,
        int totalL6Count,
        int solvedL8Count,
        int totalL8Count,
        int solvedThisCall)
    {
        SolvedL6Count = solvedL6Count;
        TotalL6Count = totalL6Count;
        SolvedL8Count = solvedL8Count;
        TotalL8Count = totalL8Count;
        SolvedThisCall = solvedThisCall;
    }
}

/// <summary>
/// Solved continuous 2 m Stage B landscape-evolution and open-channel hydraulics output for one
/// natural ridgeline-bounded sub-basin. Provides O(1) bilinear elevation, geology, and fluvial
/// sampling with zero tile seams, plus O(1) L3-bucketed stream polyline queries.
/// </summary>
public sealed class StageBSubBasinOutput
{
    private static readonly Fraction F0 = Fraction.Zero;
    private static readonly Fraction F1 = Fraction.One;
    private static readonly Fraction F0_5 = Fraction.Of(0.5);
    private static readonly Fraction F1e_6 = Fraction.Of(1.0e-6);
    private static readonly Fraction TwoThirdsFrac = Fraction.Of(2.0 / 3.0);
    private static readonly Meter M0_02 = Meter.Create(0.02);
    private static readonly Meter M0_05 = Meter.Create(0.05);
    private static readonly Meter M0_35 = Meter.Create(0.35);
    private static readonly Meter M100_0 = Meter.Create(100.0);

    private readonly Dictionary<(long L3x, long L3z), StreamReachSegment[]> _streamBuckets;
    private readonly HashSet<(long L3x, long L3z)> _activeL3Cells;

    public UnifiedSubBasinDescriptor Basin { get; }
    public Meter ValleyDatumAslMeters { get; }
    public int GridWidth => Basin.GridWidth;
    public int GridHeight => Basin.GridHeight;

    public Meter[] SurfaceElevLocalMeters { get; }
    public Meter[] RegolithDepthMeters { get; }
    public Meter[] BedrockElevLocalMeters { get; }
    public Meter[] GrainD50Meters { get; }
    public Fraction[] BedrockErodFactor { get; }
    public Fraction[] FractureWeakness { get; }
    public DischargeM3PerSec[] BankfullDischargeM3PerSec { get; }
    public bool[] InBasinMask { get; }
    public DischargeM3PerSec PourPointBankfullOutflow { get; }

    public DischargeM3PerSec[] BaseDischargeM3PerSec { get; }
    public Meter[] WaterSurfaceMeters { get; }
    public Meter[] WaterDepthMeters { get; }
    public Meter[] ChannelHalfWidthMeters { get; }
    public Fraction[] FlowDirX { get; }
    public Fraction[] FlowDirZ { get; }
    public Fraction[] WetnessFrac { get; }
    public Meter[] BedCarveMeters { get; }
    public Meter[] DistToWaterMeters { get; }
    public SpeedMps[] CurrentSpeedMps { get; }
    public ChannelSlope[] SlopeFrac { get; }
    public FroudeNumber[] FroudeNumber { get; }
    public bool[] IsStandingPond { get; }
    public bool[] IsThalweg { get; }

    internal long LastAccessTick;

    public StageBSubBasinOutput(
        UnifiedSubBasinDescriptor basin,
        Meter valleyDatumAslMeters,
        Meter[] surfaceElevLocalMeters,
        Meter[] regolithDepthMeters,
        Meter[] bedrockElevLocalMeters,
        Meter[] grainD50Meters,
        Fraction[] bedrockErodFactor,
        Fraction[] fractureWeakness,
        DischargeM3PerSec[] bankfullDischargeM3PerSec,
        bool[] inBasinMask,
        DischargeM3PerSec pourPointBankfullOutflow,
        DischargeM3PerSec[] baseDischargeM3PerSec,
        Meter[] waterSurfaceMeters,
        Meter[] waterDepthMeters,
        Meter[] channelHalfWidthMeters,
        Fraction[] flowDirX,
        Fraction[] flowDirZ,
        Fraction[] wetnessFrac,
        Meter[] bedCarveMeters,
        Meter[] distToWaterMeters,
        SpeedMps[] currentSpeedMps,
        ChannelSlope[] slopeFrac,
        FroudeNumber[] froudeNumber,
        bool[] isStandingPond,
        bool[] isThalweg,
        Dictionary<(long L3x, long L3z), StreamReachSegment[]> streamBuckets,
        HashSet<(long L3x, long L3z)> activeL3Cells)
    {
        Basin = basin ?? throw new ArgumentNullException(nameof(basin));
        ValleyDatumAslMeters = valleyDatumAslMeters;
        SurfaceElevLocalMeters = surfaceElevLocalMeters ?? throw new ArgumentNullException(nameof(surfaceElevLocalMeters));
        RegolithDepthMeters = regolithDepthMeters ?? throw new ArgumentNullException(nameof(regolithDepthMeters));
        BedrockElevLocalMeters = bedrockElevLocalMeters ?? throw new ArgumentNullException(nameof(bedrockElevLocalMeters));
        GrainD50Meters = grainD50Meters ?? throw new ArgumentNullException(nameof(grainD50Meters));
        BedrockErodFactor = bedrockErodFactor ?? throw new ArgumentNullException(nameof(bedrockErodFactor));
        FractureWeakness = fractureWeakness ?? throw new ArgumentNullException(nameof(fractureWeakness));
        BankfullDischargeM3PerSec = bankfullDischargeM3PerSec ?? throw new ArgumentNullException(nameof(bankfullDischargeM3PerSec));
        InBasinMask = inBasinMask ?? throw new ArgumentNullException(nameof(inBasinMask));
        PourPointBankfullOutflow = pourPointBankfullOutflow;
        BaseDischargeM3PerSec = baseDischargeM3PerSec ?? throw new ArgumentNullException(nameof(baseDischargeM3PerSec));
        WaterSurfaceMeters = waterSurfaceMeters ?? throw new ArgumentNullException(nameof(waterSurfaceMeters));
        WaterDepthMeters = waterDepthMeters ?? throw new ArgumentNullException(nameof(waterDepthMeters));
        ChannelHalfWidthMeters = channelHalfWidthMeters ?? throw new ArgumentNullException(nameof(channelHalfWidthMeters));
        FlowDirX = flowDirX ?? throw new ArgumentNullException(nameof(flowDirX));
        FlowDirZ = flowDirZ ?? throw new ArgumentNullException(nameof(flowDirZ));
        WetnessFrac = wetnessFrac ?? throw new ArgumentNullException(nameof(wetnessFrac));
        BedCarveMeters = bedCarveMeters ?? throw new ArgumentNullException(nameof(bedCarveMeters));
        DistToWaterMeters = distToWaterMeters ?? throw new ArgumentNullException(nameof(distToWaterMeters));
        CurrentSpeedMps = currentSpeedMps ?? throw new ArgumentNullException(nameof(currentSpeedMps));
        SlopeFrac = slopeFrac ?? throw new ArgumentNullException(nameof(slopeFrac));
        FroudeNumber = froudeNumber ?? throw new ArgumentNullException(nameof(froudeNumber));
        IsStandingPond = isStandingPond ?? throw new ArgumentNullException(nameof(isStandingPond));
        IsThalweg = isThalweg ?? throw new ArgumentNullException(nameof(isThalweg));
        _streamBuckets = streamBuckets ?? new Dictionary<(long L3x, long L3z), StreamReachSegment[]>();
        _activeL3Cells = activeL3Cells ?? new HashSet<(long L3x, long L3z)>();
    }

    [MethodImpl(MethodImplOptions.AggressiveInlining)]
    private void ComputeBilinearCoords(
        Meter xMeters,
        Meter zMeters,
        out int i00,
        out int i10,
        out int i01,
        out int i11,
        out Fraction w00,
        out Fraction w10,
        out Fraction w01,
        out Fraction w11)
    {
        int w = Basin.GridWidth;
        int h = Basin.GridHeight;
        Fraction fx = (xMeters - Basin.OriginXMeters) / Basin.CellSizeMeters - F0_5;
        Fraction fz = (zMeters - Basin.OriginZMeters) / Basin.CellSizeMeters - F0_5;
        int x0 = Math.Clamp(fx.FloorToInt(), 0, w - 2);
        int z0 = Math.Clamp(fz.FloorToInt(), 0, h - 2);
        Fraction tx = (fx - Fraction.Of(x0)).Limit01();
        Fraction tz = (fz - Fraction.Of(z0)).Limit01();

        i00 = z0 * w + x0;
        i10 = i00 + 1;
        i01 = i00 + w;
        i11 = i01 + 1;

        Fraction invTx = F1 - tx;
        Fraction invTz = F1 - tz;
        w00 = invTx * invTz;
        w10 = tx * invTz;
        w01 = invTx * tz;
        w11 = tx * tz;
    }

    /// <summary>O(1) bilinear local elevation sample above valley datum (zero tile seams).</summary>
    [MethodImpl(MethodImplOptions.AggressiveInlining)]
    public Meter SampleElevationLocalMeters(Meter xMeters, Meter zMeters)
    {
        ComputeBilinearCoords(
            xMeters, zMeters,
            out int i00, out int i10, out int i01, out int i11,
            out Fraction w00, out Fraction w10, out Fraction w01, out Fraction w11);

        Fraction z = SurfaceElevLocalMeters[i00].Meters() * w00
                   + SurfaceElevLocalMeters[i10].Meters() * w10
                   + SurfaceElevLocalMeters[i01].Meters() * w01
                   + SurfaceElevLocalMeters[i11].Meters() * w11;
        return Meter.Max(-ValleyDatumAslMeters, Meter.Meters(z));
    }

    /// <summary>O(1) bilinear regolith, bedrock, grain-size, erodibility, and fracture sample.</summary>
    public void SampleGeologyState(
        Meter xMeters,
        Meter zMeters,
        out Meter regolithThicknessMeters,
        out Meter bedrockElevLocalMeters,
        out Meter baseGrainD50Meters,
        out Fraction bedrockErodibilityFrac,
        out Fraction fractureWeaknessFrac)
    {
        ComputeBilinearCoords(
            xMeters, zMeters,
            out int i00, out int i10, out int i01, out int i11,
            out Fraction w00, out Fraction w10, out Fraction w01, out Fraction w11);

        Fraction reg = RegolithDepthMeters[i00].Meters() * w00
                     + RegolithDepthMeters[i10].Meters() * w10
                     + RegolithDepthMeters[i01].Meters() * w01
                     + RegolithDepthMeters[i11].Meters() * w11;
        Fraction bed = BedrockElevLocalMeters[i00].Meters() * w00
                     + BedrockElevLocalMeters[i10].Meters() * w10
                     + BedrockElevLocalMeters[i01].Meters() * w01
                     + BedrockElevLocalMeters[i11].Meters() * w11;
        Fraction d50 = GrainD50Meters[i00].Meters() * w00
                     + GrainD50Meters[i10].Meters() * w10
                     + GrainD50Meters[i01].Meters() * w01
                     + GrainD50Meters[i11].Meters() * w11;
        Fraction erod = BedrockErodFactor[i00] * w00
                      + BedrockErodFactor[i10] * w10
                      + BedrockErodFactor[i01] * w01
                      + BedrockErodFactor[i11] * w11;
        Fraction fracW = FractureWeakness[i00] * w00
                       + FractureWeakness[i10] * w10
                       + FractureWeakness[i01] * w01
                       + FractureWeakness[i11] * w11;

        regolithThicknessMeters = Meter.Max(Meter.Zero, Meter.Meters(reg));
        bedrockElevLocalMeters = Meter.Max(-ValleyDatumAslMeters, Meter.Meters(bed));
        baseGrainD50Meters = Meter.Max(StageBPhysicsConstants.MinD50Meters, Meter.Meters(d50));
        bedrockErodibilityFrac = Fraction.Max(F0, erod);
        fractureWeaknessFrac = fracW.Limit01();
    }

    /// <summary>
    /// O(1) continuous 2 m fluvial and optional geology sample with live flow-scale adjustment
    /// via <see cref="HydrologyField.SolveOpenChannelHydraulics"/> when <paramref name="flowScaleFrac"/> != 1.
    /// </summary>
    public LocalFluvialSample SampleAt(
        Meter xMeters,
        Meter zMeters,
        bool includeGeology,
        Fraction flowScaleFrac)
    {
        ComputeBilinearCoords(
            xMeters, zMeters,
            out int i00, out int i10, out int i01, out int i11,
            out Fraction w00, out Fraction w10, out Fraction w01, out Fraction w11);

        Meter minLocalSeaLevel = -ValleyDatumAslMeters;
        Meter zSurf = Meter.Max(
            minLocalSeaLevel,
            Meter.Meters(
                SurfaceElevLocalMeters[i00].Meters() * w00
              + SurfaceElevLocalMeters[i10].Meters() * w10
              + SurfaceElevLocalMeters[i01].Meters() * w01
              + SurfaceElevLocalMeters[i11].Meters() * w11));

        Meter reg = Meter.Zero;
        Meter bed = Meter.Max(minLocalSeaLevel, zSurf);
        Meter d50 = StageBPhysicsConstants.MinD50Meters;
        Fraction erod = F1;
        Fraction fracW = F0;
        if (includeGeology)
        {
            reg = Meter.Max(Meter.Zero, Meter.Meters(
                RegolithDepthMeters[i00].Meters() * w00
              + RegolithDepthMeters[i10].Meters() * w10
              + RegolithDepthMeters[i01].Meters() * w01
              + RegolithDepthMeters[i11].Meters() * w11));
            bed = Meter.Max(minLocalSeaLevel, Meter.Meters(
                BedrockElevLocalMeters[i00].Meters() * w00
              + BedrockElevLocalMeters[i10].Meters() * w10
              + BedrockElevLocalMeters[i01].Meters() * w01
              + BedrockElevLocalMeters[i11].Meters() * w11));
            d50 = Meter.Max(StageBPhysicsConstants.MinD50Meters, Meter.Meters(
                GrainD50Meters[i00].Meters() * w00
              + GrainD50Meters[i10].Meters() * w10
              + GrainD50Meters[i01].Meters() * w01
              + GrainD50Meters[i11].Meters() * w11));
            erod = Fraction.Max(F0,
                BedrockErodFactor[i00] * w00
              + BedrockErodFactor[i10] * w10
              + BedrockErodFactor[i01] * w01
              + BedrockErodFactor[i11] * w11);
            fracW = (FractureWeakness[i00] * w00
                   + FractureWeakness[i10] * w10
                   + FractureWeakness[i01] * w01
                   + FractureWeakness[i11] * w11).Limit01();
        }

        Fraction wet = (WetnessFrac[i00] * w00 + WetnessFrac[i10] * w10 + WetnessFrac[i01] * w01 + WetnessFrac[i11] * w11).Limit01();
        Meter carve = Meter.Max(Meter.Zero, Meter.Meters(
            BedCarveMeters[i00].Meters() * w00
          + BedCarveMeters[i10].Meters() * w10
          + BedCarveMeters[i01].Meters() * w01
          + BedCarveMeters[i11].Meters() * w11));
        Meter distW = Meter.Max(Meter.Zero, Meter.Meters(
            DistToWaterMeters[i00].Meters() * w00
          + DistToWaterMeters[i10].Meters() * w10
          + DistToWaterMeters[i01].Meters() * w01
          + DistToWaterMeters[i11].Meters() * w11));

        bool anyWet = BaseDischargeM3PerSec[i00] > DischargeM3PerSec.Zero
                   || BaseDischargeM3PerSec[i10] > DischargeM3PerSec.Zero
                   || BaseDischargeM3PerSec[i01] > DischargeM3PerSec.Zero
                   || BaseDischargeM3PerSec[i11] > DischargeM3PerSec.Zero
                   || IsStandingPond[i00] || IsStandingPond[i10] || IsStandingPond[i01] || IsStandingPond[i11];

        if (!anyWet)
        {
            return new LocalFluvialSample(
                zSurf, reg, bed,
                DischargeM3PerSec.Zero, zSurf, Meter.Zero, Meter.Zero,
                F0, F0, Fraction.Min(wet, StageBPhysicsConstants.MaxDryBankWetnessFrac),
                carve, distW,
                SpeedMps.Zero, ChannelSlope.Zero, MikeSurvival.Model.FroudeNumber.Zero,
                d50, erod, fracW, isStandingPond: false);
        }

        Fraction clampedScale = flowScaleFrac.LimitTo(StageBPhysicsConstants.MinFlowScaleFrac, StageBPhysicsConstants.MaxFlowScaleFrac);
        bool hasLiveFlowScale = (clampedScale - F1).Abs() > StageBPhysicsConstants.FlowScaleUnityEpsFrac;

        Fraction sumW = F0, wySum = F0, qSum = F0, hwSum = F0;
        Fraction spdSum = F0, slpSum = F0, frSum = F0, fxSum = F0, fzSum = F0, pondW = F0;
        Meter maxCornerDepth = Meter.Zero;

        AccumulateCorner(i00, w00, ref sumW, ref wySum, ref qSum, ref hwSum, ref spdSum, ref slpSum, ref frSum, ref fxSum, ref fzSum, ref pondW, ref maxCornerDepth);
        AccumulateCorner(i10, w10, ref sumW, ref wySum, ref qSum, ref hwSum, ref spdSum, ref slpSum, ref frSum, ref fxSum, ref fzSum, ref pondW, ref maxCornerDepth);
        AccumulateCorner(i01, w01, ref sumW, ref wySum, ref qSum, ref hwSum, ref spdSum, ref slpSum, ref frSum, ref fxSum, ref fzSum, ref pondW, ref maxCornerDepth);
        AccumulateCorner(i11, w11, ref sumW, ref wySum, ref qSum, ref hwSum, ref spdSum, ref slpSum, ref frSum, ref fxSum, ref fzSum, ref pondW, ref maxCornerDepth);

        Meter waterY = zSurf;
        Meter depth = Meter.Zero;
        DischargeM3PerSec q = DischargeM3PerSec.Zero;
        Meter halfW = Meter.Zero;
        SpeedMps spd = SpeedMps.Zero;
        ChannelSlope slp = ChannelSlope.Zero;
        FroudeNumber fr = MikeSurvival.Model.FroudeNumber.Zero;
        Fraction fx = F0;
        Fraction fz = F0;
        bool isPond = false;

        if (sumW > F1e_6)
        {
            Meter candWy = Meter.Meters(wySum / sumW);
            DischargeM3PerSec candQ = DischargeM3PerSec.M3PerSec(qSum / sumW);
            Meter candHalfW = Meter.Meters(hwSum / sumW);
            SpeedMps candSpd = SpeedMps.Mps(spdSum / sumW);
            ChannelSlope candSlp = ChannelSlope.Ratio(slpSum / sumW);
            FroudeNumber candFr = MikeSurvival.Model.FroudeNumber.Of(frSum / sumW);
            bool pondHere = pondW >= F0_5 * sumW;

            if (!pondHere && hasLiveFlowScale && candQ > DischargeM3PerSec.Zero)
            {
                ChannelSlope hydSlope = ChannelSlope.Max(StageBPhysicsConstants.MinHydSlope, candSlp);
                HydrologyField.SolveOpenChannelHydraulics(
                    candQ, hydSlope,
                    out _, out _, out Meter hCenterRef, out _, out _, out _);
                DischargeM3PerSec qLive = candQ * clampedScale;
                HydrologyField.SolveOpenChannelHydraulics(
                    qLive, hydSlope,
                    out Meter wLive, out _, out Meter hCenterLive, out candSpd, out _, out candFr);
                Meter stageDelta = hCenterLive - hCenterRef;
                candWy = candWy + stageDelta;
                candQ = qLive;
                candHalfW = Meter.Max(StageBPhysicsConstants.MinChannelWidthMeters * F0_5, wLive * F0_5);
                maxCornerDepth = Meter.Max(M0_02, maxCornerDepth + stageDelta);
            }

            Meter candDepth = candWy - zSurf;
            if (candDepth > Meter.Zero && (pondHere || sumW >= Fraction.Of(0.20) || maxCornerDepth > Meter.Zero))
            {
                waterY = candWy;
                depth = candDepth;
                q = pondHere ? DischargeM3PerSec.Max(StageBPhysicsConstants.MinRillBaseQM3PerSec, candQ) : candQ;
                halfW = candHalfW;
                slp = pondHere ? ChannelSlope.Zero : candSlp;
                Meter refD = Meter.Max(maxCornerDepth, candDepth);
                spd = pondHere ? SpeedMps.Zero : TaperShallowBankSpeed(candSpd, candDepth, refD);
                fr = pondHere ? MikeSurvival.Model.FroudeNumber.Zero : candFr;
                if (!pondHere)
                {
                    Fraction dfx = fxSum / sumW;
                    Fraction dfz = fzSum / sumW;
                    Fraction dlen = (dfx * dfx + dfz * dfz).Sqrt();
                    if (dlen > F1e_6) { fx = dfx / dlen; fz = dfz / dlen; }
                }
                wet = F1;
                isPond = pondHere;
            }
            else
            {
                if (hasLiveFlowScale && candDepth <= Meter.Zero)
                {
                    Meter dh = zSurf - candWy;
                    if (dh < M0_35)
                    {
                        Fraction liveCapWet = (F1 - ModelMath.SmoothStep(Meter.Zero, M0_35, dh)) * StageBPhysicsConstants.MaxDryBankWetnessFrac;
                        if (liveCapWet > wet) wet = liveCapWet;
                    }
                }
                wet = Fraction.Min(wet, StageBPhysicsConstants.MaxDryBankWetnessFrac);
            }
        }
        else
        {
            wet = Fraction.Min(wet, StageBPhysicsConstants.MaxDryBankWetnessFrac);
        }

        return new LocalFluvialSample(
            zSurf, reg, bed, q, waterY, depth, halfW,
            fx, fz, wet, carve, distW, spd, slp, fr,
            d50, erod, fracW, isPond);
    }

    [MethodImpl(MethodImplOptions.AggressiveInlining)]
    private void AccumulateCorner(
        int idx,
        Fraction weight,
        ref Fraction sumW,
        ref Fraction wySum,
        ref Fraction qSum,
        ref Fraction hwSum,
        ref Fraction spdSum,
        ref Fraction slpSum,
        ref Fraction frSum,
        ref Fraction fxSum,
        ref Fraction fzSum,
        ref Fraction pondW,
        ref Meter maxCornerDepth)
    {
        if (weight <= F0) return;
        bool wetCorner = WaterDepthMeters[idx] > Meter.Zero || IsThalweg[idx] || IsStandingPond[idx];
        if (!wetCorner) return;

        sumW += weight;
        wySum += WaterSurfaceMeters[idx].Meters() * weight;
        qSum += BaseDischargeM3PerSec[idx].CubicMetersPerSec() * weight;
        hwSum += ChannelHalfWidthMeters[idx].Meters() * weight;
        spdSum += CurrentSpeedMps[idx].Mps() * weight;
        slpSum += SlopeFrac[idx].RiseOverRun() * weight;
        frSum += FroudeNumber[idx].Number() * weight;
        fxSum += FlowDirX[idx] * weight;
        fzSum += FlowDirZ[idx] * weight;
        if (IsStandingPond[idx]) pondW += weight;
        if (WaterDepthMeters[idx] > maxCornerDepth) maxCornerDepth = WaterDepthMeters[idx];
    }

    [MethodImpl(MethodImplOptions.AggressiveInlining)]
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

    /// <summary>Returns all stream polyline segments intersecting L3 cell (<paramref name="l3x"/>, <paramref name="l3z"/>) in O(1).</summary>
    public StreamReachSegment[] GetStreamSegmentsForL3Cell(long l3x, long l3z)
        => _streamBuckets.TryGetValue((l3x, l3z), out StreamReachSegment[]? segs) ? segs : Array.Empty<StreamReachSegment>();

    /// <summary>Appends all stream polyline segments intersecting L3 cell (<paramref name="l3x"/>, <paramref name="l3z"/>) in O(1).</summary>
    public void CollectStreamSegmentsForL3Cell(long l3x, long l3z, List<StreamReachSegment> destination)
    {
        if (destination is null) throw new ArgumentNullException(nameof(destination));
        if (_streamBuckets.TryGetValue((l3x, l3z), out StreamReachSegment[]? segs))
        {
            for (int i = 0; i < segs.Length; i++)
                destination.Add(segs[i]);
        }
    }

    /// <summary>True if L3 cell (<paramref name="l3x"/>, <paramref name="l3z"/>) contains active fluvial discharge or a mapped stream segment.</summary>
    public bool HasFluvialActivityInL3Cell(long l3x, long l3z)
        => _activeL3Cells.Contains((l3x, l3z));
}

/// <summary>
/// Paged canonical L3 (54 m = 27 x 27 = 729 L0 2 m cells) lossless Stage B storage container.
/// Replaces retained rectangular <see cref="StageBSubBasinOutput"/> bounding-box arrays so empty exterior
/// corners are discarded immediately after solving. Every L0 cell stores completely uniform 8-byte
/// <c>MikeSurvival.Units</c> physical fields plus a 1-byte flag mask (~81 B/cell uniform, zero sparse
/// indirection); bedrock elevation is derived (<c>Surface - Regolith</c>), water surface elevation is
/// derived (<c>Surface + WaterDepth</c>), base discharge is derived (<c>Bankfull / BankfullFlowScale</c>),
/// and open-channel width/speed/slope/Froude/flow-direction are derived on the fly via
/// <see cref="HydrologyField.SolveOpenChannelHydraulics"/>.
/// </summary>
public sealed class StageBL3Container
{
    public const int SideL0 = WorldGrid.Cells2mPerL3;
    public const int CellCount = SideL0 * SideL0;

    public const byte FlagStandingPond = 1 << 0;
    public const byte FlagThalweg = 1 << 1;

    private static readonly Fraction F0 = Fraction.Zero;
    private static readonly Fraction F0_5 = Fraction.Of(0.5);
    private static readonly Fraction F1e_6 = Fraction.Of(1.0e-6);
    private static readonly Fraction InvBankfullFlowScaleFrac = Fraction.One / StageBPhysicsConstants.BankfullFlowScaleFrac;
    private static readonly Meter M4_0 = Meter.Create(4.0);
    private static readonly Meter M100_0 = Meter.Create(100.0);

    public long L3X { get; }
    public long L3Z { get; }
    public UnifiedSubBasinId SourceBasinId { get; }
    public Meter ValleyDatumAslMeters { get; }
    public bool HasFluvialActivity { get; }
    public StreamReachSegment[] StreamSegments { get; }

    // Uniform per-L0 (2 m) physical arrays (length 729; ~81 B/cell total, zero creek-vs-dry split).
    public Meter[] SurfaceElevLocalMeters { get; }
    public Meter[] RegolithDepthMeters { get; }
    public Meter[] GrainD50Meters { get; }
    public Fraction[] BedrockErodFactor { get; }
    public Fraction[] FractureWeakness { get; }
    public DischargeM3PerSec[] BankfullDischargeM3PerSec { get; }
    public Meter[] WaterDepthMeters { get; }
    public Meter[] BedCarveMeters { get; }
    public Meter[] DistToWaterMeters { get; }
    public Fraction[] WetnessFrac { get; }
    public byte[] Flags { get; }

    internal long LastAccessTick;

    public StageBL3Container(
        long l3x,
        long l3z,
        UnifiedSubBasinId sourceBasinId,
        Meter valleyDatumAslMeters,
        bool hasFluvialActivity,
        StreamReachSegment[] streamSegments,
        Meter[] surfaceElevLocalMeters,
        Meter[] regolithDepthMeters,
        Meter[] grainD50Meters,
        Fraction[] bedrockErodFactor,
        Fraction[] fractureWeakness,
        DischargeM3PerSec[] bankfullDischargeM3PerSec,
        Meter[] waterDepthMeters,
        Meter[] bedCarveMeters,
        Meter[] distToWaterMeters,
        Fraction[] wetnessFrac,
        byte[] flags,
        long lastAccessTick)
    {
        L3X = l3x;
        L3Z = l3z;
        SourceBasinId = sourceBasinId;
        ValleyDatumAslMeters = valleyDatumAslMeters;
        HasFluvialActivity = hasFluvialActivity;
        StreamSegments = streamSegments ?? Array.Empty<StreamReachSegment>();
        SurfaceElevLocalMeters = surfaceElevLocalMeters ?? throw new ArgumentNullException(nameof(surfaceElevLocalMeters));
        RegolithDepthMeters = regolithDepthMeters ?? throw new ArgumentNullException(nameof(regolithDepthMeters));
        GrainD50Meters = grainD50Meters ?? throw new ArgumentNullException(nameof(grainD50Meters));
        BedrockErodFactor = bedrockErodFactor ?? throw new ArgumentNullException(nameof(bedrockErodFactor));
        FractureWeakness = fractureWeakness ?? throw new ArgumentNullException(nameof(fractureWeakness));
        BankfullDischargeM3PerSec = bankfullDischargeM3PerSec ?? throw new ArgumentNullException(nameof(bankfullDischargeM3PerSec));
        WaterDepthMeters = waterDepthMeters ?? throw new ArgumentNullException(nameof(waterDepthMeters));
        BedCarveMeters = bedCarveMeters ?? throw new ArgumentNullException(nameof(bedCarveMeters));
        DistToWaterMeters = distToWaterMeters ?? throw new ArgumentNullException(nameof(distToWaterMeters));
        WetnessFrac = wetnessFrac ?? throw new ArgumentNullException(nameof(wetnessFrac));
        Flags = flags ?? throw new ArgumentNullException(nameof(flags));
        LastAccessTick = lastAccessTick;
    }

    [MethodImpl(MethodImplOptions.AggressiveInlining)]
    public Meter GetBedrockElevLocalMeters(int localIdx)
        => Meter.Max(
            -ValleyDatumAslMeters,
            SurfaceElevLocalMeters[localIdx] - RegolithDepthMeters[localIdx]);

    [MethodImpl(MethodImplOptions.AggressiveInlining)]
    public DischargeM3PerSec GetBaseDischargeM3PerSec(int localIdx)
        => BankfullDischargeM3PerSec[localIdx] * InvBankfullFlowScaleFrac;

    [MethodImpl(MethodImplOptions.AggressiveInlining)]
    public Meter GetWaterSurfaceMeters(int localIdx)
        => SurfaceElevLocalMeters[localIdx] + WaterDepthMeters[localIdx];

    [MethodImpl(MethodImplOptions.AggressiveInlining)]
    public bool IsStandingPond(int localIdx)
        => (Flags[localIdx] & FlagStandingPond) != 0;

    [MethodImpl(MethodImplOptions.AggressiveInlining)]
    public bool IsThalweg(int localIdx)
        => (Flags[localIdx] & FlagThalweg) != 0;

    [MethodImpl(MethodImplOptions.AggressiveInlining)]
    public bool IsWetCorner(int localIdx)
        => WaterDepthMeters[localIdx] > Meter.Zero
        || (Flags[localIdx] & (FlagStandingPond | FlagThalweg)) != 0;

    /// <summary>
    /// Losslessly unpacks every interior L3 (54 m) cell of a transient <see cref="StageBSubBasinOutput"/>
    /// workspace into uniform paged <see cref="StageBL3Container"/> instances (27 x 27 = 729 L0 cells each),
    /// discarding all empty exterior bounding-box corners.
    /// </summary>
    public static List<StageBL3Container> UnpackFromSubBasinOutput(StageBSubBasinOutput output)
    {
        if (output is null) throw new ArgumentNullException(nameof(output));

        UnifiedSubBasinDescriptor basin = output.Basin;
        (long Ix, long Iz)[] interior = basin.InteriorL3Cells;
        int count = interior.Length;
        if (count == 0)
            return new List<StageBL3Container>(0);

        int w = basin.GridWidth;
        int h = basin.GridHeight;
        long originL3Ix = basin.OriginL3Ix;
        long originL3Iz = basin.OriginL3Iz;
        UnifiedSubBasinId basinId = basin.Id;
        Meter valleyDatum = output.ValleyDatumAslMeters;
        long nowTick = Stopwatch.GetTimestamp();
        Fraction bfScale = StageBPhysicsConstants.BankfullFlowScaleFrac;

        Meter[] srcSurf = output.SurfaceElevLocalMeters;
        Meter[] srcReg = output.RegolithDepthMeters;
        Meter[] srcD50 = output.GrainD50Meters;
        Fraction[] srcErod = output.BedrockErodFactor;
        Fraction[] srcFracW = output.FractureWeakness;
        DischargeM3PerSec[] srcBankQ = output.BankfullDischargeM3PerSec;
        DischargeM3PerSec[] srcBaseQ = output.BaseDischargeM3PerSec;
        Meter[] srcDepth = output.WaterDepthMeters;
        Meter[] srcCarve = output.BedCarveMeters;
        Meter[] srcDistW = output.DistToWaterMeters;
        Fraction[] srcWet = output.WetnessFrac;
        bool[] srcPond = output.IsStandingPond;
        bool[] srcThalweg = output.IsThalweg;

        var results = new StageBL3Container?[count];

        void UnpackOne(int i)
        {
            (long l3x, long l3z) = interior[i];
            int bx = (int)((l3x - originL3Ix) * SideL0);
            int bz = (int)((l3z - originL3Iz) * SideL0);
            if (bx < 0 || bz < 0 || bx + SideL0 > w || bz + SideL0 > h)
                return;

            var surf = new Meter[CellCount];
            var reg = new Meter[CellCount];
            var d50 = new Meter[CellCount];
            var erod = new Fraction[CellCount];
            var fracW = new Fraction[CellCount];
            var bankQ = new DischargeM3PerSec[CellCount];
            var depth = new Meter[CellCount];
            var carve = new Meter[CellCount];
            var distW = new Meter[CellCount];
            var wet = new Fraction[CellCount];
            var flags = new byte[CellCount];

            for (int lz = 0; lz < SideL0; lz++)
            {
                int srcRow = (bz + lz) * w + bx;
                int dstRow = lz * SideL0;
                for (int lx = 0; lx < SideL0; lx++)
                {
                    int srcIdx = srcRow + lx;
                    int dstIdx = dstRow + lx;
                    surf[dstIdx] = srcSurf[srcIdx];
                    reg[dstIdx] = srcReg[srcIdx];
                    d50[dstIdx] = srcD50[srcIdx];
                    erod[dstIdx] = srcErod[srcIdx];
                    fracW[dstIdx] = srcFracW[srcIdx];
                    depth[dstIdx] = srcDepth[srcIdx];
                    carve[dstIdx] = srcCarve[srcIdx];
                    distW[dstIdx] = srcDistW[srcIdx];
                    wet[dstIdx] = srcWet[srcIdx];

                    byte fl = 0;
                    if (srcPond[srcIdx]) fl |= FlagStandingPond;
                    if (srcThalweg[srcIdx]) fl |= FlagThalweg;
                    flags[dstIdx] = fl;

                    // Preserve exact channel/pond baseflow Q across both thalweg and wet lateral creek cells:
                    // BaseDischarge = BankfullDischargeM3PerSec / BankfullFlowScaleFrac.
                    DischargeM3PerSec bq = srcBaseQ[srcIdx];
                    bankQ[dstIdx] = (fl != 0 || srcDepth[srcIdx] > Meter.Zero) && bq > DischargeM3PerSec.Zero
                        ? bq * bfScale
                        : srcBankQ[srcIdx];
                }
            }

            StreamReachSegment[] segs = output.GetStreamSegmentsForL3Cell(l3x, l3z);
            bool hasFluvial = output.HasFluvialActivityInL3Cell(l3x, l3z);

            results[i] = new StageBL3Container(
                l3x,
                l3z,
                basinId,
                valleyDatum,
                hasFluvial,
                segs,
                surf,
                reg,
                d50,
                erod,
                fracW,
                bankQ,
                depth,
                carve,
                distW,
                wet,
                flags,
                nowTick);
        }

        if (count >= 16)
            Parallel.For(0, count, UnpackOne);
        else
        {
            for (int i = 0; i < count; i++)
                UnpackOne(i);
        }

        var list = new List<StageBL3Container>(count);
        for (int i = 0; i < count; i++)
        {
            if (results[i] is { } c)
                list.Add(c);
        }
        return list;
    }

    /// <summary>
    /// On-demand diagnostic reconstruction of a transient <see cref="StageBSubBasinOutput"/> from resident
    /// paged <see cref="StageBL3Container"/>s without retaining rectangular sub-basin buffers in cache.
    /// </summary>
    public static StageBSubBasinOutput ReconstructSubBasinOutput(
        UnifiedSubBasinDescriptor basin,
        Meter valleyDatumAslMeters,
        DischargeM3PerSec pourPointBankfullOutflow,
        IReadOnlyList<StageBL3Container> containers)
    {
        if (basin is null) throw new ArgumentNullException(nameof(basin));
        if (containers is null) throw new ArgumentNullException(nameof(containers));

        int w = basin.GridWidth;
        int h = basin.GridHeight;
        int n = w * h;
        long originL3Ix = basin.OriginL3Ix;
        long originL3Iz = basin.OriginL3Iz;

        var surf = new Meter[n];
        var reg = new Meter[n];
        var bed = new Meter[n];
        var d50 = new Meter[n];
        var erod = new Fraction[n];
        var fracW = new Fraction[n];
        var bankQ = new DischargeM3PerSec[n];
        var inBasinMask = new bool[n];
        var baseQ = new DischargeM3PerSec[n];
        var waterY = new Meter[n];
        var depth = new Meter[n];
        var halfW = new Meter[n];
        var dirX = new Fraction[n];
        var dirZ = new Fraction[n];
        var wet = new Fraction[n];
        var carve = new Meter[n];
        var distW = new Meter[n];
        var speed = new SpeedMps[n];
        var slope = new ChannelSlope[n];
        var froude = new FroudeNumber[n];
        var pond = new bool[n];
        var thalweg = new bool[n];

        for (int i = 0; i < n; i++)
            distW[i] = M100_0;

        var streamBuckets = new Dictionary<(long L3x, long L3z), StreamReachSegment[]>();
        var activeL3Cells = new HashSet<(long L3x, long L3z)>();

        for (int ci = 0; ci < containers.Count; ci++)
        {
            StageBL3Container c = containers[ci];
            int bx = (int)((c.L3X - originL3Ix) * SideL0);
            int bz = (int)((c.L3Z - originL3Iz) * SideL0);
            if (bx < 0 || bz < 0 || bx + SideL0 > w || bz + SideL0 > h)
                continue;

            if (c.StreamSegments.Length > 0)
                streamBuckets[(c.L3X, c.L3Z)] = c.StreamSegments;
            if (c.HasFluvialActivity)
                activeL3Cells.Add((c.L3X, c.L3Z));

            for (int lz = 0; lz < SideL0; lz++)
            {
                int dstRow = (bz + lz) * w + bx;
                int srcRow = lz * SideL0;
                for (int lx = 0; lx < SideL0; lx++)
                {
                    int srcIdx = srcRow + lx;
                    int dstIdx = dstRow + lx;
                    inBasinMask[dstIdx] = true;
                    Meter sVal = c.SurfaceElevLocalMeters[srcIdx];
                    Meter dVal = c.WaterDepthMeters[srcIdx];
                    surf[dstIdx] = sVal;
                    reg[dstIdx] = c.RegolithDepthMeters[srcIdx];
                    bed[dstIdx] = c.GetBedrockElevLocalMeters(srcIdx);
                    d50[dstIdx] = c.GrainD50Meters[srcIdx];
                    erod[dstIdx] = c.BedrockErodFactor[srcIdx];
                    fracW[dstIdx] = c.FractureWeakness[srcIdx];
                    bankQ[dstIdx] = c.BankfullDischargeM3PerSec[srcIdx];
                    depth[dstIdx] = dVal;
                    waterY[dstIdx] = sVal + dVal;
                    carve[dstIdx] = c.BedCarveMeters[srcIdx];
                    distW[dstIdx] = c.DistToWaterMeters[srcIdx];
                    wet[dstIdx] = c.WetnessFrac[srcIdx];

                    bool isPond = c.IsStandingPond(srcIdx);
                    bool isTh = c.IsThalweg(srcIdx);
                    pond[dstIdx] = isPond;
                    thalweg[dstIdx] = isTh;

                    if (isPond || isTh || dVal > Meter.Zero)
                    {
                        DischargeM3PerSec qVal = c.GetBaseDischargeM3PerSec(srcIdx);
                        baseQ[dstIdx] = isPond
                            ? DischargeM3PerSec.Max(StageBPhysicsConstants.MinRillBaseQM3PerSec, qVal)
                            : qVal;
                    }
                }
            }
        }

        // Derive open-channel hydraulics cleanly on wet cells from SurfaceElevLocalMeters finite differences.
        Meter twoCellSpan = WorldGrid.L0Meters + WorldGrid.L0Meters;
        for (int gz = 0; gz < h; gz++)
        {
            int row = gz * w;
            for (int gx = 0; gx < w; gx++)
            {
                int idx = row + gx;
                if (!inBasinMask[idx]) continue;
                bool isPond = pond[idx];
                if (isPond)
                {
                    halfW[idx] = M4_0;
                    continue;
                }
                if (!(thalweg[idx] || depth[idx] > Meter.Zero)) continue;
                DischargeM3PerSec qVal = baseQ[idx];
                if (qVal <= DischargeM3PerSec.Zero) continue;

                Meter zC = surf[idx];
                bool hasXm = gx > 0 && inBasinMask[idx - 1];
                bool hasXp = gx + 1 < w && inBasinMask[idx + 1];
                bool hasZm = gz > 0 && inBasinMask[idx - w];
                bool hasZp = gz + 1 < h && inBasinMask[idx + w];

                Fraction dzDx = (hasXm && hasXp)
                    ? (surf[idx + 1] - surf[idx - 1]) / twoCellSpan
                    : (hasXp ? (surf[idx + 1] - zC) / WorldGrid.L0Meters
                        : (hasXm ? (zC - surf[idx - 1]) / WorldGrid.L0Meters : F0));
                Fraction dzDz = (hasZm && hasZp)
                    ? (surf[idx + w] - surf[idx - w]) / twoCellSpan
                    : (hasZp ? (surf[idx + w] - zC) / WorldGrid.L0Meters
                        : (hasZm ? (zC - surf[idx - w]) / WorldGrid.L0Meters : F0));

                Fraction gradMag = (dzDx * dzDx + dzDz * dzDz).Sqrt();
                if (gradMag > F1e_6)
                {
                    dirX[idx] = -dzDx / gradMag;
                    dirZ[idx] = -dzDz / gradMag;
                }

                ChannelSlope hydSlope = ChannelSlope.Max(StageBPhysicsConstants.MinHydSlope, ChannelSlope.Ratio(gradMag));
                HydrologyField.SolveOpenChannelHydraulics(
                    qVal, hydSlope,
                    out Meter widthM, out _, out _,
                    out SpeedMps spdMps, out _, out FroudeNumber frNum);

                halfW[idx] = Meter.Max(StageBPhysicsConstants.MinChannelWidthMeters * F0_5, widthM * F0_5);
                speed[idx] = spdMps;
                slope[idx] = hydSlope;
                froude[idx] = frNum;
            }
        }

        return new StageBSubBasinOutput(
            basin,
            valleyDatumAslMeters,
            surf,
            reg,
            bed,
            d50,
            erod,
            fracW,
            bankQ,
            inBasinMask,
            pourPointBankfullOutflow,
            baseQ,
            waterY,
            depth,
            halfW,
            dirX,
            dirZ,
            wet,
            carve,
            distW,
            speed,
            slope,
            froude,
            pond,
            thalweg,
            streamBuckets,
            activeL3Cells);
    }
}
