using System;
using System.Collections.Generic;
using System.Diagnostics;
using System.Runtime.CompilerServices;
using System.Threading.Tasks;

namespace MikeSurvival.Model;

/// <summary>
/// Physical parameters shared by historical basin evolution and its published fields.
/// </summary>
public static partial class StageBPhysicsConstants
{
    public static readonly Meter CellSizeMeters = WorldGrid.L0Meters;
    public static readonly AreaM2 CellAreaM2 = WorldGrid.L0AreaM2;

    public const int ErosionSteps = 30;
    public const int WeatheringSteps = 10;
    public static readonly int ErosionStepsPerWeatheringStep = WeatheringStride(ErosionSteps,WeatheringSteps);

    private static int WeatheringStride(int updates,int periods)
    {
        if (periods <= 0 || updates <= 0 || updates % periods != 0)
            throw new InvalidOperationException("Uniform erosion intervals must divide the weathering periods exactly.");
        return updates/periods;
    }
    // [D] Equal physical-time target across fluvial refinements (stage-b-creep.md).
    private const int CreepIntegrationSteps = 2400;
    public const int HillSubstepsPerSpaceStep = (CreepIntegrationSteps + ErosionSteps - 1) / ErosionSteps;

    public static readonly WorldYears TotalYears = WorldYears.Years(Fraction.Of(10000.0));
    public static readonly WorldYears ErosionStepYears = TotalYears / Fraction.Of(ErosionSteps);
    public static readonly WorldYears WeatheringStepYears = TotalYears / Fraction.Of(WeatheringSteps);
    public static readonly WorldYears HillSubstepYears = ErosionStepYears / Fraction.Of(HillSubstepsPerSpaceStep);

    // [D] Regional Qbf per projected area (Segura & Pitlick 2010, Table 1).
    // This also converts routed geological discharge back to SPACE drainage area.
    public static readonly SpeedMps FormativeRunoffRateMps = SpeedMps.Mps(Fraction.Of(96.4e-9));

    // SPACE two-layer fluvial incision & sediment transport (Shobe et al. 2017; Yuan et al. 2019)
    public static readonly ManningRoughness ManningN = ManningRoughness.Of(Fraction.Of(0.045));
    public static readonly Fraction CriticalShieldsTauStarFrac = Fraction.Of(0.045);
    public static readonly Fraction SedimentSpecificGravityMinusOneFrac = Fraction.Of(1.65);
    public static readonly Fraction GravityMps2Frac = Fraction.Of(9.80665);
    public static readonly DensityKgPerM3 RhoWaterKgPerM3 = DensityKgPerM3.KgPerM3(Fraction.Of(1000.0));
    public static readonly Fraction SubmergedRhoGFrac = RhoWaterKgPerM3.KgPerM3() * SedimentSpecificGravityMinusOneFrac * GravityMps2Frac;
    public static readonly ErodibilityPerYear SoilErodibilityKPerYear = ErodibilityPerYear.PerYear(Fraction.Of(7.8e-4));
    public static readonly ErodibilityPerYear BedrockErodibilityKPerYear = ErodibilityPerYear.PerYear(Fraction.Of(3.8e-7));
    public static readonly Meter AlluvialShieldScaleHStarMeters = Meter.Create(0.20);
    public static readonly Fraction SedimentDepositionRatioGFrac = Fraction.Of(0.21);

    // Stage A climate anchors used by the inherited regional survey.
    public static readonly Meter FrostCrackLowAslMeters = Meter.Create(2800.0);
    public static readonly Meter FrostCrackPeakAslMeters = Meter.Create(3350.0);

    // Priority-Flood and material limits
    public static readonly Meter MinElevMeters = -VoronoiRockiesTerrain.DefaultValleyDatumAslMeters;
    public static readonly Meter MinBedrockElevMeters = -VoronoiRockiesTerrain.DefaultValleyDatumAslMeters;
    public static readonly Meter MinD50Meters = Meter.Create(0.001);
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
/// Initial condition for one whole mapped watershed. No internal boundary data.
/// </summary>
public sealed class StageBSubBasinInput
{
    public bool PublishPages { get; set; }
    public bool MapPublishedFields { get; set; }
    /// <summary>For speculative work, poll after a safe fence. False promotes the solve to foreground.</summary>
    public Func<bool>? BackgroundPending { get; set; }
    public UnifiedSubBasinDescriptor Basin { get; }
    public VoronoiRockiesTerrain Voronoi { get; }
    public RockiesGeologyField Geology { get; }
    public Meter ValleyDatumAslMeters { get; }

    public StageBSubBasinInput(UnifiedSubBasinDescriptor basin, VoronoiRockiesTerrain voronoi,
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
    public StageBSubBasinInput ResolveBoundary(Func<int,bool> represented)
    {
        var resolved = Basin.ResolveBoundary(represented);
        if (ReferenceEquals(Basin,resolved)) return this;
        return new StageBSubBasinInput(resolved,Voronoi,Geology,ValleyDatumAslMeters)
        {
            PublishPages = PublishPages, MapPublishedFields = MapPublishedFields, BackgroundPending = BackgroundPending
        };
    }
}

/// <summary>Device pressure or a hard resource limit prevented speculative terrain preparation.</summary>
public sealed class StageBDeferredException : Exception
{
    public bool DeviceLimit { get; }
    public StageBDeferredException(string message, bool deviceLimit=false) : base(message)
        => DeviceLimit=deviceLimit;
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

    public StageBBedDiagnostics(Meter maxFluvialUndershootMeters,
        Meter maxPitBeforeWeatheringMeters, Meter weatheringAtDeepestExposedPitMeters, Meter maxParentMeanDeficitMeters)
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
    public Meter[] SedimentExportSizesMeters { get; internal set; } = new Meter[StageBPhysicsConstants.ErosionSteps];
    public Func<long, long, UnifiedSubBasinId, StageBL3Container>? ReadPage { get; set; }
    private static readonly Fraction F0 = Fraction.Zero;
    private static readonly Fraction F1 = Fraction.One;
    private static readonly Fraction F0_5 = Fraction.Of(0.5);
    public UnifiedSubBasinDescriptor Basin { get; }
    public Meter ValleyDatumAslMeters { get; }
    public int GridWidth => Basin.GridWidth;
    public int GridHeight => Basin.GridHeight;

    public VolumeM3[] SedimentExportVolumesM3 { get; internal set; } = new VolumeM3[StageBPhysicsConstants.ErosionSteps];
    public RefinedBed Columns { get; internal set; } = RefinedBed.Empty;
    public StageBBedDiagnostics? BedDiagnostics { get; internal set; }
    public Meter[] SurfaceElevLocalMeters { get; }
    public Meter[] RegolithDepthMeters { get; }
    public Meter[] BedrockElevLocalMeters { get; }
    public Meter[] GrainD50Meters { get; }
    public Fraction[] BedrockErodFactor { get; }
    public Fraction[] FractureWeakness { get; }
    public DischargeM3PerSec[] BankfullDischargeM3PerSec { get; }
    public bool[] InBasinMask { get; }
    /// <summary>Integrated forcing, summed over all resolved exports.</summary>
    public DischargeM3PerSec PourPointBankfullOutflow { get; }
    public IReadOnlyList<StageBOutletResult> OutletResults { get; internal set; } = Array.Empty<StageBOutletResult>();
    public Meter[] BedCarveMeters { get; }
    public RockInventory Rocks { get; internal set; } = new();

    internal long LastAccessTick;

    public void AttachGeologicalState(RockInventory inventory, StageBBedDiagnostics measurements,
        RefinedBed? columns = null, IReadOnlyList<StageBOutletResult>? outlets = null)
    {
        Rocks = inventory;
        BedDiagnostics = measurements;
        if (columns != null) Columns = columns;
        if (outlets != null) OutletResults = outlets;
    }

    /// <summary>Packed publication. Dense views are reconstructed only when requested.</summary>
    public StageBSubBasinOutput(UnifiedSubBasinDescriptor basin, Meter valleyDatumAslMeters,
        DischargeM3PerSec pourPointBankfullOutflow)
        : this(basin, valleyDatumAslMeters, Array.Empty<Meter>(), Array.Empty<Meter>(),
            Array.Empty<Meter>(), Array.Empty<Meter>(), Array.Empty<Fraction>(), Array.Empty<Fraction>(),
            Array.Empty<DischargeM3PerSec>(), Array.Empty<bool>(), pourPointBankfullOutflow, Array.Empty<Meter>())
    { }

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
        DischargeM3PerSec pourPointBankfullOutflow, Meter[] bedCarveMeters)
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
        return Meter.Max(-ValleyDatumAslMeters, Meter.Meters(z) + Columns.Sample(i00,GridWidth,w10+w11,w01+w11).SurfaceMeters);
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

        BedDeparture fine = Columns.Sample(i00,GridWidth,w10+w11,w01+w11);
        regolithThicknessMeters = Meter.Max(Meter.Zero, Meter.Meters(reg) + fine.SoilMeters);
        bedrockElevLocalMeters = Meter.Max(-ValleyDatumAslMeters, Meter.Meters(bed+reg) + fine.SurfaceMeters - regolithThicknessMeters);
        baseGrainD50Meters = Meter.Max(StageBPhysicsConstants.MinD50Meters, Meter.Meters(d50));
        bedrockErodibilityFrac = Fraction.Max(F0, erod);
        fractureWeaknessFrac = fracW.Limit01();
    }
}

/// <summary>One 54 m page of the geological terrain.</summary>
public sealed class StageBL3Container
{
    public const int SideL0 = WorldGrid.Cells2mPerL3;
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
    public Fraction[] BedrockErodFactor { get; }
    public Fraction[] FractureWeakness { get; }
    public DischargeM3PerSec[] BankfullDischargeM3PerSec { get; }
    public Meter[] BedCarveMeters { get; }
    public IReadOnlyList<RockDeposit> Rocks { get; private set; } = Array.Empty<RockDeposit>();
    private RockInventory? _budget;
    private VolumeM3[] _exportVolumesM3 = Array.Empty<VolumeM3>();
    private Meter[] _exportGrainMeters = Array.Empty<Meter>();
    private IReadOnlyList<StageBOutletResult> _outlets = Array.Empty<StageBOutletResult>();

    public void AttachSurface(RefinedBed columns, RockInventory inventory, VolumeM3[] exported, Meter[] exportGrainMeters,
        IReadOnlyList<StageBOutletResult>? outlets = null)
    {
        Columns = columns;
        Rocks = inventory.At(L3X,L3Z);
        _budget = inventory;
        _exportVolumesM3 = exported;
        _exportGrainMeters = exportGrainMeters;
        _outlets = outlets ?? Array.Empty<StageBOutletResult>();
    }

    internal long LastAccessTick;

    public StageBL3Container(
        long l3x,
        long l3z,
        UnifiedSubBasinId sourceBasinId,
        Meter valleyDatumAslMeters,
        Meter[] surfaceElevLocalMeters,
        Meter[] regolithDepthMeters,
        Meter[] grainD50Meters,
        Fraction[] bedrockErodFactor,
        Fraction[] fractureWeakness,
        DischargeM3PerSec[] bankfullDischargeM3PerSec,
        Meter[] bedCarveMeters,
        long lastAccessTick)
    {
        L3X = l3x;
        L3Z = l3z;
        SourceBasinId = sourceBasinId;
        ValleyDatumAslMeters = valleyDatumAslMeters;
        SurfaceElevLocalMeters = surfaceElevLocalMeters ?? throw new ArgumentNullException(nameof(surfaceElevLocalMeters));
        RegolithDepthMeters = regolithDepthMeters ?? throw new ArgumentNullException(nameof(regolithDepthMeters));
        GrainD50Meters = grainD50Meters ?? throw new ArgumentNullException(nameof(grainD50Meters));
        BedrockErodFactor = bedrockErodFactor ?? throw new ArgumentNullException(nameof(bedrockErodFactor));
        FractureWeakness = fractureWeakness ?? throw new ArgumentNullException(nameof(fractureWeakness));
        BankfullDischargeM3PerSec = bankfullDischargeM3PerSec ?? throw new ArgumentNullException(nameof(bankfullDischargeM3PerSec));
        BedCarveMeters = bedCarveMeters ?? throw new ArgumentNullException(nameof(bedCarveMeters));
        LastAccessTick = lastAccessTick;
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
        long nowTick = Stopwatch.GetTimestamp();

        Meter[] srcSurf = output.SurfaceElevLocalMeters;
        Meter[] srcReg = output.RegolithDepthMeters;
        Meter[] srcD50 = output.GrainD50Meters;
        Fraction[] srcErod = output.BedrockErodFactor;
        Fraction[] srcFracW = output.FractureWeakness;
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

            results[i] = new StageBL3Container(
                l3x,
                l3z,
                basinId,
                valleyDatum,
                surf,
                reg,
                d50,
                erod,
                fracW,
                bankQ,
                carve,
                nowTick) { Columns = patches == null ? RefinedBed.Empty : new RefinedBed(patches), Rocks = output.Rocks.At(l3x, l3z), _budget = output.Rocks, _exportVolumesM3 = output.SedimentExportVolumesM3, _exportGrainMeters = output.SedimentExportSizesMeters, _outlets = output.OutletResults };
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
                    Meter sVal = c.SurfaceElevLocalMeters[srcIdx];
                    surf[dstIdx] = sVal;
                    reg[dstIdx] = c.RegolithDepthMeters[srcIdx];
                    bed[dstIdx] = c.GetBedrockElevLocalMeters(srcIdx);
                    d50[dstIdx] = c.GrainD50Meters[srcIdx];
                    erod[dstIdx] = c.BedrockErodFactor[srcIdx];
                    fracW[dstIdx] = c.FractureWeakness[srcIdx];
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
            pourPointBankfullOutflow,
            carve)
        {
            Columns = new RefinedBed(patches),
            OutletResults = containers.Count > 0 ? containers[0]._outlets : Array.Empty<StageBOutletResult>(),
            SedimentExportVolumesM3 = containers.Count > 0 ? containers[0]._exportVolumesM3 : Array.Empty<VolumeM3>(),
            SedimentExportSizesMeters = containers.Count > 0 ? containers[0]._exportGrainMeters : Array.Empty<Meter>(),
            Rocks = containers.Count > 0 ? containers[0]._budget ?? new() : new()
        };
    }
}
