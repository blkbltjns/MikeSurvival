using System;
using System.Collections.Generic;
using System.Runtime.CompilerServices;
using System.Threading.Tasks;

namespace MikeSurvival.Model;

/// <summary>
/// Physical parameters shared by Stage B historical landscape evolution (SPACE two-layer fluvial incision
/// and sediment transport, exponential bedrock weathering, and nonlinear hillslope creep) and its published fields.
/// </summary>
public static class StageBPhysicsConstants
{
    /// <summary>Fine L0 grid cell width (2 m).</summary>
    public static readonly Meter CellSizeMeters = WorldGrid.L0Meters;
    /// <summary>Fine L0 grid cell planimetric area (4 m^2).</summary>
    public static readonly AreaM2 CellAreaM2 = WorldGrid.L0AreaM2;

    /// <summary>Number of discrete fluvial erosion epochs integrated across <see cref="TotalYears"/>.</summary>
    public const int ErosionSteps = 30;
    /// <summary>Number of bedrock chemical/mechanical weathering intervals across <see cref="TotalYears"/>.</summary>
    public const int WeatheringSteps = 10;
    /// <summary>Number of fluvial erosion epochs per weathering interval.</summary>
    public static readonly int ErosionStepsPerWeatheringStep = WeatheringStride(ErosionSteps, WeatheringSteps);

    private static int WeatheringStride(int updates, int periods)
    {
        if (periods <= 0 || updates <= 0 || updates % periods != 0)
            throw new InvalidOperationException("Uniform erosion intervals must divide the weathering periods exactly.");
        return updates / periods;
    }

    // [D] Equal physical-time target across fluvial refinements (stage-b-creep.md).
    private const int CreepIntegrationSteps = 2400;
    /// <summary>Number of explicit hillslope creep substeps per SPACE fluvial erosion epoch.</summary>
    public const int HillSubstepsPerSpaceStep = (CreepIntegrationSteps + ErosionSteps - 1) / ErosionSteps;

    /// <summary>Total geological evolution horizon (10,000 years).</summary>
    public static readonly WorldYears TotalYears = WorldYears.Years(Fraction.Of(10000.0));
    /// <summary>Elapsed geological time per SPACE fluvial erosion epoch.</summary>
    public static readonly WorldYears ErosionStepYears = TotalYears / Fraction.Of(ErosionSteps);
    /// <summary>Elapsed geological time per bedrock weathering interval.</summary>
    public static readonly WorldYears WeatheringStepYears = TotalYears / Fraction.Of(WeatheringSteps);
    /// <summary>Elapsed geological time per nonlinear hillslope creep substep.</summary>
    public static readonly WorldYears HillSubstepYears = ErosionStepYears / Fraction.Of(HillSubstepsPerSpaceStep);

    /// <summary>
    /// Regional bankfull discharge (<c>Q_bf</c>) per unit projected drainage area (Segura &amp; Pitlick 2010, Table 1) [D].
    /// Also converts routed geological discharge back to effective drainage area for SPACE incision.
    /// </summary>
    public static readonly SpeedMps FormativeRunoffRateMps = SpeedMps.Mps(Fraction.Of(96.4e-9));

    /// <summary>
    /// Manning bed roughness coefficient <c>n</c> used in SPACE (Stream Power with Alluvium Conservation
    /// and Entrainment; Shobe et al. 2017; Yuan et al. 2019) hydraulics.
    /// </summary>
    public static readonly ManningRoughness ManningN = ManningRoughness.Of(Fraction.Of(0.045));
    /// <summary>Critical Shields dimensionless shear stress <c>tau*_c</c> for incipient bedload motion.</summary>
    public static readonly Fraction CriticalShieldsTauStarFrac = Fraction.Of(0.045);
    /// <summary>Submerged specific gravity <c>(rho_s / rho_w) - 1 = 1.65</c> for quartz/granite sediment in water.</summary>
    public static readonly Fraction SedimentSpecificGravityMinusOneFrac = Fraction.Of(1.65);
    /// <summary>Standard gravitational acceleration <c>g</c> (9.80665 m/s^2).</summary>
    public static readonly AccelerationMps2 GravityMps2 = AccelerationMps2.StandardGravity;
    /// <summary>Freshwater bulk density <c>rho_w</c> (1,000 kg/m^3).</summary>
    public static readonly DensityKgPerM3 RhoWaterKgPerM3 = DensityKgPerM3.KgPerM3(Fraction.Of(1000.0));
    /// <summary>Submerged sediment specific weight <c>(rho_s - rho_w) * g</c> (N/m^3).</summary>
    public static readonly SpecificWeightNPerM3 SubmergedRhoGNPerM3 =
        (RhoWaterKgPerM3 * GravityMps2) * SedimentSpecificGravityMinusOneFrac;
    /// <summary>SPACE mobile alluvium/soil entrainment erodibility coefficient <c>K_s</c> (1/yr).</summary>
    public static readonly ErodibilityPerYear SoilErodibilityKPerYear = ErodibilityPerYear.PerYear(Fraction.Of(7.8e-4));
    /// <summary>SPACE bedrock incision erodibility coefficient <c>K_r</c> (1/yr).</summary>
    public static readonly ErodibilityPerYear BedrockErodibilityKPerYear = ErodibilityPerYear.PerYear(Fraction.Of(3.8e-7));
    /// <summary>
    /// SPACE alluvial bedrock-shielding depth scale <c>H*</c> (m): bedrock incision decays as
    /// <c>exp(-H / H*)</c> beneath an alluvial cover of thickness <c>H</c> (Shobe et al. 2017).
    /// </summary>
    public static readonly Meter AlluvialShieldScaleHStarMeters = Meter.Create(0.20);
    /// <summary>SPACE dimensionless settling-velocity-to-runoff deposition ratio <c>G</c> (Yuan et al. 2019).</summary>
    public static readonly Fraction SedimentDepositionRatioGFrac = Fraction.Of(0.21);

    /// <summary>Lower bound on tracked median grain diameter <c>D_50</c> (1 mm).</summary>
    public static readonly Meter MinD50Meters = Meter.Create(0.001);

    /// <summary>Uniform starting mobile regolith thickness (Gordon Gulch mean pit depth; Shea 2013) [D].</summary>
    public static readonly Meter InitialMobileDepthMeters = Meter.Create(0.39);
    /// <summary>Starting regional subsurface median grain diameter <c>D_50</c> (Williams Fork; Segura &amp; Pitlick 2015) [D].</summary>
    public static readonly Meter InitialGrainDiameterMeters = Meter.Create(0.014);
    /// <summary>Median grain diameter <c>D_50</c> supplied by freshly weathered or detached bedrock substrate [D].</summary>
    public static readonly Meter SubstrateGrainDiameterMeters = Meter.Create(0.024);
    /// <summary>
    /// Exponential soil-production depth scale <c>H*</c> (m) in the Heimsath et al. (1997) depth law
    /// <c>P(H) = P_bare * exp(-H / H*)</c> [D].
    /// </summary>
    public static readonly Meter SoilProdDepthScaleHStarMeters = Meter.Create(0.50);
    /// <summary>Bedrock-to-regolith dry bulk density expansion ratio <c>rho_rock / rho_soil</c> [D].</summary>
    public static readonly Fraction RockToSoilDensityRatioFrac = Fraction.Of(1.35);
    /// <summary>
    /// Baseline granitic chemical depletion fraction (<c>CDF</c>): fraction of weathered bedrock mass
    /// exported in dissolved solution rather than retained as solid regolith [D].
    /// </summary>
    public static readonly Fraction GraniticBaseCdfFrac = Fraction.Of(0.24);
    /// <summary>Additional chemical depletion fraction (<c>CDF</c>) gained across fully fractured fault zones [D].</summary>
    public static readonly Fraction GraniticFractureCdfBoostFrac = Fraction.Of(0.14);
    /// <summary>Bare-bedrock soil-production lowering thickness per weathering interval (65 mm/kyr reference) [D].</summary>
    public static Meter BareProductionPerStepMeters =>
        Meter.Create(0.065) * (WeatheringStepYears / WorldYears.Years(Fraction.Of(1000)));
    /// <summary>Unshielded frost-shattering headwall retreat distance per weathering interval (1.9 m/kyr reference) [D].</summary>
    public static Meter WallRetreatPerStepMeters =>
        Meter.Create(1.9) * (WeatheringStepYears / WorldYears.Years(Fraction.Of(1000)));

    /// <summary>Linear hillslope creep diffusivity <c>D</c> (m^2/yr) from Roering et al. (1999) [D].</summary>
    public static readonly DiffusivityM2PerYear BaseHillslopeDiffusivityM2PerYr =
        DiffusivityM2PerYear.M2PerYear(Fraction.Of(0.0032));
    /// <summary>
    /// Square of the nonlinear hillslope creep critical slope <c>S_c^2 = 1.25^2</c> in the Roering et al. (1999)
    /// sediment flux law <c>q_s = -D * S / (1 - (S / S_c)^2)</c> [D].
    /// </summary>
    public static readonly Fraction HillsideCriticalSlopeScSqFrac = Fraction.Of(1.25 * 1.25);
    /// <summary>Granular angle-of-repose tangent <c>tan(33 deg)</c> limiting gravitational slope failure [D].</summary>
    public static readonly Fraction HillsideReposeSlopeTanFrac = Fraction.Of(Math.Tan(33.0 * Math.PI / 180.0));
}

/// <summary>Elevation, regolith and bedrock at a world coordinate.</summary>
public readonly struct LocalFluvialSample
{
    public Meter SurfaceElevMeters { get; }
    public Meter RegolithDepthMeters { get; }
    public Meter BedrockElevMeters { get; }
    public Meter BedCarveMeters { get; }
    public Meter BaseGrainD50Meters { get; }
    public Fraction BedrockErodibilityFactor { get; }
    public Fraction FractureWeaknessFrac { get; }

    public LocalFluvialSample(
        Meter surface, Meter regolith, Meter bedrock, Meter carve,
        Meter grain, Fraction erodibility, Fraction weakness)
    {
        SurfaceElevMeters = surface;
        RegolithDepthMeters = regolith;
        BedrockElevMeters = bedrock;
        BedCarveMeters = carve;
        BaseGrainD50Meters = grain;
        BedrockErodibilityFactor = erodibility;
        FractureWeaknessFrac = weakness;
    }
}

public enum StageBBackgroundMode { ContinueBackground, PromoteToForeground, Cancel }

/// <summary>
/// Compute backend contract for solving continuous 2 m Stage B landscape evolution over a natural
/// ridgeline-bounded sub-basin (implemented by Vulkan GPU <c>GpuStageBCompute</c> in Godot and by
/// lightweight synthetic test backends in headless tests).
/// </summary>
public interface IStageBSubBasinCompute
{
    string BackendName { get; }
    StageBSubBasinOutput SolveSubBasin(StageBSubBasinInput input);
    bool TrySolveSubBasin(StageBSubBasinInput input, out StageBSubBasinOutput? output);
}

/// <summary>
/// Initial condition for one whole mapped watershed. No internal boundary data.
/// </summary>
public sealed class StageBSubBasinInput
{
    public bool PublishPages { get; set; }
    public bool MapPublishedFields { get; set; }
    /// <summary>For speculative work, poll after a safe fence to continue, promote to foreground, or cancel.</summary>
    public Func<StageBBackgroundMode>? BackgroundMode { get; set; }
    public UnifiedSubBasinDescriptor Basin { get; }
    public VoronoiRockiesTerrain Voronoi { get; }
    public RockiesGeologyField Geology { get; }
    public Meter ValleyDatumAslMeters { get; }

    public StageBSubBasinInput(
        UnifiedSubBasinDescriptor basin, VoronoiRockiesTerrain voronoi,
        RockiesGeologyField geology, Meter valleyDatumAslMeters)
    {
        Basin = basin ?? throw new ArgumentNullException(nameof(basin));
        if (basin.OutletFaces.Count == 0)
            throw new ArgumentException("Stage B requires a surveyed watershed with an exterior outlet.", nameof(basin));
        Voronoi = voronoi ?? throw new ArgumentNullException(nameof(voronoi));
        Geology = geology ?? throw new ArgumentNullException(nameof(geology));
        ValleyDatumAslMeters = valleyDatumAslMeters;
    }

    /// <summary>Use identical contact membership for the historical and live boundaries.</summary>
    public StageBSubBasinInput ResolveBoundary(Func<int, bool> represented)
    {
        var resolved = Basin.ResolveBoundary(represented);
        if (ReferenceEquals(Basin, resolved)) return this;
        return new StageBSubBasinInput(resolved, Voronoi, Geology, ValleyDatumAslMeters)
        {
            PublishPages = PublishPages, MapPublishedFields = MapPublishedFields, BackgroundMode = BackgroundMode
        };
    }
}

/// <summary>Device pressure or a hard resource limit prevented speculative terrain preparation.</summary>
public sealed class StageBDeferredException : Exception
{
    public bool DeviceLimit { get; }
    public StageBDeferredException(string message, bool deviceLimit = false) : base(message)
        => DeviceLimit = deviceLimit;
}

/// <summary>Physical watershed and sector coverage at the requested point.</summary>
public readonly struct StageBCoverageStatus
{
    public bool IsActiveWatershedSolved { get; }
    public int SolvedL7Count { get; }
    public int TotalL7Count { get; }
    public int SolvedThisCall { get; }
    public bool IsL7Complete => TotalL7Count > 0 && SolvedL7Count >= TotalL7Count;

    public StageBCoverageStatus(bool isActiveWatershedSolved, int solvedL7Count, int totalL7Count, int solvedThisCall)
    {
        IsActiveWatershedSolved = isActiveWatershedSolved;
        SolvedL7Count = solvedL7Count;
        TotalL7Count = totalL7Count;
        SolvedThisCall = solvedThisCall;
    }
}

/// <summary>Measured by the originating erosion solve, independent of page residency.</summary>
public readonly struct StageBBedDiagnostics
{
    public Meter MaxFluvialUndershootMeters { get; }
    public Meter MaxPitBeforeWeatheringMeters { get; }
    public Meter WeatheringAtDeepestExposedPitMeters { get; }
    public Meter MaxParentMeanDeficitMeters { get; }

    public StageBBedDiagnostics(
        Meter maxFluvialUndershootMeters,
        Meter maxPitBeforeWeatheringMeters,
        Meter weatheringAtDeepestExposedPitMeters,
        Meter maxParentMeanDeficitMeters)
    {
        MaxFluvialUndershootMeters = maxFluvialUndershootMeters;
        MaxPitBeforeWeatheringMeters = maxPitBeforeWeatheringMeters;
        WeatheringAtDeepestExposedPitMeters = weatheringAtDeepestExposedPitMeters;
        MaxParentMeanDeficitMeters = maxParentMeanDeficitMeters;
    }
}

/// <summary>Measured external fluxes for one resolved historical control.</summary>
public readonly record struct StageBOutletResult(
    UnifiedOutletFace Face, DischargeM3PerSec FinalOutflowM3PerSec, Meter IncisionMeters,
    IReadOnlyList<VolumeM3> SedimentExportVolumesM3, IReadOnlyList<Meter> SedimentExportSizesMeters);

/// <summary>Final bed, material stores and geological discharge for a single sub-basin.</summary>
public sealed class StageBSubBasinOutput
{
    private static readonly Fraction F0_5 = Fraction.Of(0.5);

    public Meter[] SedimentExportSizesMeters { get; internal set; } = new Meter[StageBPhysicsConstants.ErosionSteps];
    public Func<long, long, UnifiedSubBasinId, StageBL3Container>? ReadPage { get; set; }
    public UnifiedSubBasinDescriptor Basin { get; }
    public Meter ValleyDatumAslMeters { get; }
    public int GridWidth => Basin.GridWidth;
    public int GridHeight => Basin.GridHeight;
    public bool HasDenseFields => SurfaceElevLocalMeters.Length > 0;

    public VolumeM3[] SedimentExportVolumesM3 { get; internal set; } = new VolumeM3[StageBPhysicsConstants.ErosionSteps];
    public RefinedBed Columns { get; internal set; } = RefinedBed.Empty;
    public StageBBedDiagnostics? BedDiagnostics { get; internal set; }
    public Meter[] SurfaceElevLocalMeters { get; }
    public Meter[] RegolithDepthMeters { get; }
    public Meter[] BedrockElevLocalMeters { get; }
    public Meter[] GrainD50Meters { get; }
    public Fraction[] BedrockErodibilityFactor { get; }
    public Fraction[] FractureWeaknessFrac { get; }
    public DischargeM3PerSec[] BankfullDischargeM3PerSec { get; }
    public bool[] InBasinMask { get; }
    /// <summary>Integrated forcing, summed over all resolved exports.</summary>
    public DischargeM3PerSec PourPointBankfullOutflowM3PerSec { get; }
    public IReadOnlyList<StageBOutletResult> OutletResults { get; internal set; } = Array.Empty<StageBOutletResult>();
    public Meter[] BedCarveMeters { get; }
    public RockInventory Rocks { get; internal set; } = new();

    public void AttachGeologicalState(
        RockInventory inventory, StageBBedDiagnostics measurements,
        RefinedBed? columns = null, IReadOnlyList<StageBOutletResult>? outlets = null)
    {
        Rocks = inventory;
        BedDiagnostics = measurements;
        if (columns != null) Columns = columns;
        if (outlets != null) OutletResults = outlets;
    }

    /// <summary>Packed publication. Dense views are reconstructed only when requested.</summary>
    public StageBSubBasinOutput(
        UnifiedSubBasinDescriptor basin, Meter valleyDatumAslMeters,
        DischargeM3PerSec pourPointBankfullOutflowM3PerSec)
        : this(basin, valleyDatumAslMeters, Array.Empty<Meter>(), Array.Empty<Meter>(),
            Array.Empty<Meter>(), Array.Empty<Meter>(), Array.Empty<Fraction>(), Array.Empty<Fraction>(),
            Array.Empty<DischargeM3PerSec>(), Array.Empty<bool>(), pourPointBankfullOutflowM3PerSec, Array.Empty<Meter>())
    { }

    public StageBSubBasinOutput(
        UnifiedSubBasinDescriptor basin,
        Meter valleyDatumAslMeters,
        Meter[] surfaceElevLocalMeters,
        Meter[] regolithDepthMeters,
        Meter[] bedrockElevLocalMeters,
        Meter[] grainD50Meters,
        Fraction[] bedrockErodibilityFactor,
        Fraction[] fractureWeaknessFrac,
        DischargeM3PerSec[] bankfullDischargeM3PerSec,
        bool[] inBasinMask,
        DischargeM3PerSec pourPointBankfullOutflowM3PerSec,
        Meter[] bedCarveMeters)
    {
        Basin = basin ?? throw new ArgumentNullException(nameof(basin));
        ValleyDatumAslMeters = valleyDatumAslMeters;
        SurfaceElevLocalMeters = surfaceElevLocalMeters ?? throw new ArgumentNullException(nameof(surfaceElevLocalMeters));
        RegolithDepthMeters = regolithDepthMeters ?? throw new ArgumentNullException(nameof(regolithDepthMeters));
        BedrockElevLocalMeters = bedrockElevLocalMeters ?? throw new ArgumentNullException(nameof(bedrockElevLocalMeters));
        GrainD50Meters = grainD50Meters ?? throw new ArgumentNullException(nameof(grainD50Meters));
        BedrockErodibilityFactor = bedrockErodibilityFactor ?? throw new ArgumentNullException(nameof(bedrockErodibilityFactor));
        FractureWeaknessFrac = fractureWeaknessFrac ?? throw new ArgumentNullException(nameof(fractureWeaknessFrac));
        BankfullDischargeM3PerSec = bankfullDischargeM3PerSec ?? throw new ArgumentNullException(nameof(bankfullDischargeM3PerSec));
        InBasinMask = inBasinMask ?? throw new ArgumentNullException(nameof(inBasinMask));
        PourPointBankfullOutflowM3PerSec = pourPointBankfullOutflowM3PerSec;
        BedCarveMeters = bedCarveMeters ?? throw new ArgumentNullException(nameof(bedCarveMeters));
    }

    [MethodImpl(MethodImplOptions.AggressiveInlining)]
    private void ComputeBilinearCoords(
        Meter xMeters,
        Meter zMeters,
        out int i00,
        out int i10,
        out int i01,
        out int i11,
        out Fraction tx,
        out Fraction tz)
    {
        if (!HasDenseFields)
            throw new InvalidOperationException(
                "Cannot sample dense fields on a packed page-backed StageBSubBasinOutput; read via ReadPage or StageBCoverageManager.");

        int w = Basin.GridWidth;
        int h = Basin.GridHeight;
        Fraction fx = (xMeters - Basin.OriginXMeters) / Basin.CellSizeMeters - F0_5;
        Fraction fz = (zMeters - Basin.OriginZMeters) / Basin.CellSizeMeters - F0_5;
        int x0 = Math.Clamp(fx.FloorToInt(), 0, w - 2);
        int z0 = Math.Clamp(fz.FloorToInt(), 0, h - 2);
        tx = (fx - Fraction.Of(x0)).Limit01();
        tz = (fz - Fraction.Of(z0)).Limit01();

        i00 = z0 * w + x0;
        i10 = i00 + 1;
        i01 = i00 + w;
        i11 = i01 + 1;
    }

    /// <summary>O(1) bilinear local elevation sample above valley datum (zero tile seams).</summary>
    [MethodImpl(MethodImplOptions.AggressiveInlining)]
    public Meter SampleElevationLocalMeters(Meter xMeters, Meter zMeters)
    {
        ComputeBilinearCoords(
            xMeters, zMeters,
            out int i00, out int i10, out int i01, out int i11,
            out Fraction tx, out Fraction tz);

        return Columns.CreateStencil(i00, GridWidth, tx, tz).SampleSurface(
            SurfaceElevLocalMeters[i00],
            SurfaceElevLocalMeters[i10],
            SurfaceElevLocalMeters[i01],
            SurfaceElevLocalMeters[i11],
            -ValleyDatumAslMeters);
    }
}

/// <summary>One 54 m page of the geological terrain. Retains only page-local fields and deposits.</summary>
public sealed class StageBL3Container
{
    public const int SideL0 = WorldGrid.L0PerL3Axis;
    public const int CellCount = SideL0 * SideL0;

    public long L3X { get; }
    public long L3Z { get; }
    public UnifiedSubBasinId SourceBasinId { get; }
    public Meter ValleyDatumAslMeters { get; }

    // Uniform per-L0 (2 m) physical arrays, 729 cells per page.
    public RefinedBed Columns { get; internal set; } = RefinedBed.Empty;
    public Meter[] SurfaceElevLocalMeters { get; }
    public Meter[] RegolithDepthMeters { get; }
    public Meter[] GrainD50Meters { get; }
    public Fraction[] BedrockErodibilityFactor { get; }
    public Fraction[] FractureWeaknessFrac { get; }
    public DischargeM3PerSec[] BankfullDischargeM3PerSec { get; }
    public Meter[] BedCarveMeters { get; }
    public IReadOnlyList<RockDeposit> Rocks { get; private set; } = Array.Empty<RockDeposit>();

    public void AttachSurface(RefinedBed columns, IReadOnlyList<RockDeposit> rocks)
    {
        Columns = columns ?? throw new ArgumentNullException(nameof(columns));
        Rocks = rocks ?? Array.Empty<RockDeposit>();
    }

    public StageBL3Container(
        long l3x,
        long l3z,
        UnifiedSubBasinId sourceBasinId,
        Meter valleyDatumAslMeters,
        Meter[] surfaceElevLocalMeters,
        Meter[] regolithDepthMeters,
        Meter[] grainD50Meters,
        Fraction[] bedrockErodibilityFactor,
        Fraction[] fractureWeaknessFrac,
        DischargeM3PerSec[] bankfullDischargeM3PerSec,
        Meter[] bedCarveMeters)
    {
        L3X = l3x;
        L3Z = l3z;
        SourceBasinId = sourceBasinId;
        ValleyDatumAslMeters = valleyDatumAslMeters;
        SurfaceElevLocalMeters = surfaceElevLocalMeters ?? throw new ArgumentNullException(nameof(surfaceElevLocalMeters));
        RegolithDepthMeters = regolithDepthMeters ?? throw new ArgumentNullException(nameof(regolithDepthMeters));
        GrainD50Meters = grainD50Meters ?? throw new ArgumentNullException(nameof(grainD50Meters));
        BedrockErodibilityFactor = bedrockErodibilityFactor ?? throw new ArgumentNullException(nameof(bedrockErodibilityFactor));
        FractureWeaknessFrac = fractureWeaknessFrac ?? throw new ArgumentNullException(nameof(fractureWeaknessFrac));
        BankfullDischargeM3PerSec = bankfullDischargeM3PerSec ?? throw new ArgumentNullException(nameof(bankfullDischargeM3PerSec));
        BedCarveMeters = bedCarveMeters ?? throw new ArgumentNullException(nameof(bedCarveMeters));
    }

    [MethodImpl(MethodImplOptions.AggressiveInlining)]
    public Meter GetBedrockElevLocalMeters(int localIdx)
        => Meter.Max(
            -ValleyDatumAslMeters,
            SurfaceElevLocalMeters[localIdx] - RegolithDepthMeters[localIdx]);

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

        Meter[] srcSurf = output.SurfaceElevLocalMeters;
        Meter[] srcReg = output.RegolithDepthMeters;
        Meter[] srcD50 = output.GrainD50Meters;
        Fraction[] srcErod = output.BedrockErodibilityFactor;
        Fraction[] srcFracW = output.FractureWeaknessFrac;
        DischargeM3PerSec[] srcBankQ = output.BankfullDischargeM3PerSec;
        Meter[] srcCarve = output.BedCarveMeters;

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
            var carve = new Meter[CellCount];
            Dictionary<int, RefinedBedPatch>? patches = null;

            for (int lz = 0; lz < SideL0; lz++)
            {
                int srcRow = (bz + lz) * w + bx;
                int dstRow = lz * SideL0;
                for (int lx = 0; lx < SideL0; lx++)
                {
                    int srcIdx = srcRow + lx;
                    int dstIdx = dstRow + lx;
                    if (output.Columns.Patches.TryGetValue(srcIdx, out var patch))
                        (patches ??= new Dictionary<int, RefinedBedPatch>()).Add(dstIdx, patch);
                    surf[dstIdx] = srcSurf[srcIdx];
                    reg[dstIdx] = srcReg[srcIdx];
                    d50[dstIdx] = srcD50[srcIdx];
                    erod[dstIdx] = srcErod[srcIdx];
                    fracW[dstIdx] = srcFracW[srcIdx];
                    carve[dstIdx] = srcCarve[srcIdx];
                    bankQ[dstIdx] = srcBankQ[srcIdx];
                }
            }

            var container = new StageBL3Container(
                l3x, l3z, basinId, valleyDatum,
                surf, reg, d50, erod, fracW, bankQ, carve);
            container.AttachSurface(
                patches == null ? RefinedBed.Empty : new RefinedBed(patches),
                output.Rocks.At(l3x, l3z));
            results[i] = container;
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
    /// Basin-wide inventory, outlets, and exports are passed explicitly from the publication header.
    /// </summary>
    public static StageBSubBasinOutput ReconstructSubBasinOutput(
        UnifiedSubBasinDescriptor basin,
        Meter valleyDatumAslMeters,
        DischargeM3PerSec pourPointBankfullOutflowM3PerSec,
        IReadOnlyList<StageBL3Container> containers,
        RockInventory? rocks = null,
        IReadOnlyList<StageBOutletResult>? outlets = null,
        VolumeM3[]? sedimentExportVolumesM3 = null,
        Meter[]? sedimentExportSizesMeters = null,
        StageBBedDiagnostics? bedDiagnostics = null)
    {
        if (basin is null) throw new ArgumentNullException(nameof(basin));
        if (containers is null) throw new ArgumentNullException(nameof(containers));

        int w = basin.GridWidth;
        int h = basin.GridHeight;
        int n = checked(w * h);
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
        var carve = new Meter[n];
        var patches = new Dictionary<int, RefinedBedPatch>();
        for (int ci = 0; ci < containers.Count; ci++)
        {
            StageBL3Container c = containers[ci];
            int bx = (int)((c.L3X - originL3Ix) * SideL0);
            int bz = (int)((c.L3Z - originL3Iz) * SideL0);
            if (bx < 0 || bz < 0 || bx + SideL0 > w || bz + SideL0 > h)
                continue;

            for (int lz = 0; lz < SideL0; lz++)
            {
                int dstRow = (bz + lz) * w + bx;
                int srcRow = lz * SideL0;
                for (int lx = 0; lx < SideL0; lx++)
                {
                    int srcIdx = srcRow + lx;
                    int dstIdx = dstRow + lx;
                    inBasinMask[dstIdx] = true;
                    if (c.Columns.Patches.TryGetValue(srcIdx, out var patch))
                        patches.Add(dstIdx, patch);
                    surf[dstIdx] = c.SurfaceElevLocalMeters[srcIdx];
                    reg[dstIdx] = c.RegolithDepthMeters[srcIdx];
                    bed[dstIdx] = c.GetBedrockElevLocalMeters(srcIdx);
                    d50[dstIdx] = c.GrainD50Meters[srcIdx];
                    erod[dstIdx] = c.BedrockErodibilityFactor[srcIdx];
                    fracW[dstIdx] = c.FractureWeaknessFrac[srcIdx];
                    bankQ[dstIdx] = c.BankfullDischargeM3PerSec[srcIdx];
                    carve[dstIdx] = c.BedCarveMeters[srcIdx];
                }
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
            pourPointBankfullOutflowM3PerSec,
            carve)
        {
            Columns = new RefinedBed(patches),
            OutletResults = outlets ?? Array.Empty<StageBOutletResult>(),
            SedimentExportVolumesM3 = sedimentExportVolumesM3 ?? Array.Empty<VolumeM3>(),
            SedimentExportSizesMeters = sedimentExportSizesMeters ?? Array.Empty<Meter>(),
            Rocks = rocks ?? new RockInventory(),
            BedDiagnostics = bedDiagnostics
        };
    }
}
