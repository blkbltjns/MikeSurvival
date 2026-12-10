using System;
using System.Runtime.CompilerServices;

namespace MikeSurvival.Model;

/// <summary>
/// Canonical spatial and temporal discretization constants for the Tier-1 Unified Multi-Rate
/// Watershed History Engine (<see cref="WatershedHydrologyHistory"/>).
/// Uses the locked centered power-of-two grid ([-512, +512) 1,024 m macro-cells of 16 x 16 = 256
/// unified 64 m sub-cells) and canonical USGS Oct-1 Water Year / fixed sub-daily clock grid.
/// </summary>
public static class WatershedHistoryConstants
{
    public const int SubCellsPerMacroAxis = 16;
    public const int SubCellsPerMacroCell = SubCellsPerMacroAxis * SubCellsPerMacroAxis; // 256
    public const int CenteredSubOffset = SubCellsPerMacroAxis / 2; // 8 -> sub0 = cell * 16 - 8

    public const int DefaultHourlyRingCapacity = 336;   // 14 days [D]
    public const int ExtendedHourlyRingCapacity = 720;  // 30 days [D]
    public const int DefaultDailyRingCapacity = 365;    // 1 year [D]
    public const int ExtendedDailyRingCapacity = 730;   // 2 years [D]

    public const long DefaultSubDailyStartDay = -14;    // Canonical sub-daily cutoff [D]
    public const int UsgsWaterYearStartDayOfYear = 274; // October 1 (non-leap year)

    public static readonly Meter SubCellSizeMeters = Meter.Create(64.0);
    public static readonly Meter MacroCellSizeMeters = Meter.Create(1024.0);
    public static readonly AreaM2 SubCellAreaM2 = AreaM2.SquareMeters(4096.0);

    public static readonly WorldSeconds SecondsPerHour = WorldSeconds.Seconds(3600.0);
    public static readonly WorldSeconds SecondsPerDay = WorldSeconds.Seconds(86400.0);
    public static readonly Fraction DaysPerYearFrac = Fraction.Of(365.0);
    public static readonly Fraction HoursPerDayFrac = Fraction.Of(24.0);
    public static readonly Fraction SecondsPerHourFrac = Fraction.Of(3600.0);
    public static readonly Fraction SecondsPerDayFrac = Fraction.Of(86400.0);

    private static readonly Fraction HalfFrac = Fraction.Of(0.5);

    /// <summary>Euclidean integer floor division safe for negative coordinates and pre-Day-0 epochs.</summary>
    [MethodImpl(MethodImplOptions.AggressiveInlining)]
    public static long FloorDiv(long a, long b)
    {
        long q = a / b;
        long r = a % b;
        if (r != 0 && ((a ^ b) < 0))
            q--;
        return q;
    }

    /// <summary>Euclidean integer floor division for 32-bit signed coordinates.</summary>
    [MethodImpl(MethodImplOptions.AggressiveInlining)]
    public static int FloorDiv(int a, int b)
    {
        int q = a / b;
        int r = a % b;
        if (r != 0 && ((a ^ b) < 0))
            q--;
        return q;
    }

    /// <summary>Maps a world coordinate (m) to its 0-aligned 64 m unified sub-cell index.</summary>
    [MethodImpl(MethodImplOptions.AggressiveInlining)]
    public static int WorldToSubCoord(Meter worldCoordMeters)
        => (worldCoordMeters / SubCellSizeMeters).FloorToInt();

    /// <summary>Maps a 64 m unified sub-cell index to its centered [-512, +512) 1,024 m macro-cell index.</summary>
    [MethodImpl(MethodImplOptions.AggressiveInlining)]
    public static int SubToMacroCoord(int worldSubCoord)
        => FloorDiv(worldSubCoord + CenteredSubOffset, SubCellsPerMacroAxis);

    /// <summary>First 64 m world sub-cell index along an axis inside <paramref name="macroCellCoord"/>.</summary>
    [MethodImpl(MethodImplOptions.AggressiveInlining)]
    public static int MacroToSub0(int macroCellCoord)
        => macroCellCoord * SubCellsPerMacroAxis - CenteredSubOffset;

    /// <summary>Local [0..15] index within its owning centered 1,024 m macro-cell.</summary>
    [MethodImpl(MethodImplOptions.AggressiveInlining)]
    public static int WorldSubToLocalCoord(int worldSubCoord)
    {
        int macro = SubToMacroCoord(worldSubCoord);
        return worldSubCoord - MacroToSub0(macro);
    }

    /// <summary>World center coordinate (m) of a 64 m unified sub-cell.</summary>
    [MethodImpl(MethodImplOptions.AggressiveInlining)]
    public static Meter SubToWorldCenterMeters(int worldSubCoord)
        => SubCellSizeMeters * (Fraction.Of(worldSubCoord) + HalfFrac);
}

/// <summary>Signed global coordinate of a 64 m unified sub-cell with canonical (WorldSubZ, WorldSubX) ordering.</summary>
public readonly struct SubCellCoord : IEquatable<SubCellCoord>, IComparable<SubCellCoord>
{
    public int WorldSubX { get; }
    public int WorldSubZ { get; }

    public SubCellCoord(int worldSubX, int worldSubZ)
    {
        WorldSubX = worldSubX;
        WorldSubZ = worldSubZ;
    }

    public MacroCellCoord MacroCell => new(
        WatershedHistoryConstants.SubToMacroCoord(WorldSubX),
        WatershedHistoryConstants.SubToMacroCoord(WorldSubZ));

    public int LocalSubX => WatershedHistoryConstants.WorldSubToLocalCoord(WorldSubX);
    public int LocalSubZ => WatershedHistoryConstants.WorldSubToLocalCoord(WorldSubZ);
    public int LocalSubIndex => LocalSubZ * WatershedHistoryConstants.SubCellsPerMacroAxis + LocalSubX;

    public int CompareTo(SubCellCoord other)
    {
        int cz = WorldSubZ.CompareTo(other.WorldSubZ);
        return cz != 0 ? cz : WorldSubX.CompareTo(other.WorldSubX);
    }

    public bool Equals(SubCellCoord other) => WorldSubX == other.WorldSubX && WorldSubZ == other.WorldSubZ;
    public override bool Equals(object? obj) => obj is SubCellCoord other && Equals(other);
    public override int GetHashCode() => HashCode.Combine(WorldSubX, WorldSubZ);
    public static bool operator ==(SubCellCoord a, SubCellCoord b) => a.Equals(b);
    public static bool operator !=(SubCellCoord a, SubCellCoord b) => !a.Equals(b);
    public override string ToString() => $"Sub({WorldSubX},{WorldSubZ})";
}

/// <summary>Signed coordinate of a centered 1,024 m macro-cell with canonical (CellZ, CellX) ordering.</summary>
public readonly struct MacroCellCoord : IEquatable<MacroCellCoord>, IComparable<MacroCellCoord>
{
    public int CellX { get; }
    public int CellZ { get; }

    public MacroCellCoord(int cellX, int cellZ)
    {
        CellX = cellX;
        CellZ = cellZ;
    }

    public int CompareTo(MacroCellCoord other)
    {
        int cz = CellZ.CompareTo(other.CellZ);
        return cz != 0 ? cz : CellX.CompareTo(other.CellX);
    }

    public bool Equals(MacroCellCoord other) => CellX == other.CellX && CellZ == other.CellZ;
    public override bool Equals(object? obj) => obj is MacroCellCoord other && Equals(other);
    public override int GetHashCode() => HashCode.Combine(CellX, CellZ);
    public static bool operator ==(MacroCellCoord a, MacroCellCoord b) => a.Equals(b);
    public static bool operator !=(MacroCellCoord a, MacroCellCoord b) => !a.Equals(b);
    public override string ToString() => $"Macro({CellX},{CellZ})";
}

/// <summary>
/// Vegetation-to-hydrology coupling state for a single 64 m sub-cell.
/// Drives canopy rain/snow interception, Beer-Lambert snowmelt shading, separated bare-soil
/// Ritchie/Priestley-Taylor evaporation, and LAI-driven Jarvis-Stewart / Penman-Monteith transpiration
/// so <c>EcohydrologyField</c> plugs directly into <see cref="WatershedHydrologyHistory"/>.
/// </summary>
public readonly struct SubCellVegetationCoupling
{
    private static readonly Fraction DefaultBeerK = Fraction.Of(0.50);
    private static readonly Fraction WindAttenCoeff = Fraction.Of(0.65);
    private static readonly Meter RainCapPerLaiMeters = Meter.Create(0.0002); // Rutter et al. (1971): 0.2 mm / LAI
    private static readonly Meter SnowCapPerOverstoryLaiMeters = Meter.Create(0.0030); // Conifer canopy snow storage [D]

    public LeafAreaIndex OverstoryLai { get; }
    public LeafAreaIndex UnderstoryLai { get; }
    public LeafAreaIndex ActiveTranspirationLai { get; }
    public Fraction OverstoryCoverFrac { get; }
    public Fraction CanopyInterceptionFrac { get; }
    public Fraction CanopyTransmittance { get; }
    public Fraction GroundWindMultiplier { get; }
    public Fraction BareGroundFrac { get; }
    public Meter RainInterceptionCapacityMeters { get; }
    public Meter SnowInterceptionCapacityMeters { get; }
    public ConductanceMps CanopyConductanceMps { get; }
    public Fraction DaysSinceRain { get; }

    public SubCellVegetationCoupling(
        LeafAreaIndex overstoryLai,
        LeafAreaIndex understoryLai,
        LeafAreaIndex activeTranspirationLai,
        Fraction overstoryCoverFrac,
        Fraction canopyInterceptionFrac,
        Fraction canopyTransmittance,
        Fraction groundWindMultiplier,
        Fraction bareGroundFrac,
        Meter rainInterceptionCapacityMeters,
        Meter snowInterceptionCapacityMeters,
        ConductanceMps canopyConductanceMps,
        Fraction daysSinceRain)
    {
        OverstoryLai = overstoryLai;
        UnderstoryLai = understoryLai;
        ActiveTranspirationLai = activeTranspirationLai;
        OverstoryCoverFrac = overstoryCoverFrac.Limit01();
        CanopyInterceptionFrac = canopyInterceptionFrac.Limit01();
        CanopyTransmittance = canopyTransmittance.Limit01();
        GroundWindMultiplier = groundWindMultiplier.Limit01();
        BareGroundFrac = bareGroundFrac.Limit01();
        RainInterceptionCapacityMeters = Meter.Max(Meter.Zero, rainInterceptionCapacityMeters);
        SnowInterceptionCapacityMeters = Meter.Max(Meter.Zero, snowInterceptionCapacityMeters);
        CanopyConductanceMps = canopyConductanceMps;
        DaysSinceRain = Fraction.Max(Fraction.Zero, daysSinceRain);
    }

    /// <summary>Completely bare / cleared patch with zero canopy interception and full solar exposure.</summary>
    public static SubCellVegetationCoupling Bare { get; } = FromLai(LeafAreaIndex.Zero, LeafAreaIndex.Zero);

    /// <summary>
    /// Builds a consistent Beer-Lambert vegetation coupling view from overstory and understory LAI.
    /// </summary>
    public static SubCellVegetationCoupling FromLai(
        LeafAreaIndex overstoryLai,
        LeafAreaIndex understoryLai,
        Fraction? extinctionK = null,
        LeafAreaIndex? activeTranspirationLai = null,
        ConductanceMps? canopyConductanceMps = null,
        Fraction? daysSinceRain = null)
    {
        Fraction k = extinctionK ?? DefaultBeerK;
        LeafAreaIndex totalLai = overstoryLai + understoryLai;
        LeafAreaIndex activeLai = activeTranspirationLai ?? totalLai;

        Fraction overstoryTrans = (-(k * overstoryLai.Index())).Exp().Limit01();
        Fraction overstoryCover = (Fraction.One - overstoryTrans).Limit01();
        Fraction totalTrans = (-(k * totalLai.Index())).Exp().Limit01();
        Fraction totalInterception = (Fraction.One - totalTrans).Limit01();
        Fraction windMult = (Fraction.One - WindAttenCoeff * overstoryCover).Limit01();

        Meter rainCap = RainCapPerLaiMeters * totalLai.Index();
        Meter snowCap = SnowCapPerOverstoryLaiMeters * overstoryLai.Index();

        return new SubCellVegetationCoupling(
            overstoryLai: overstoryLai,
            understoryLai: understoryLai,
            activeTranspirationLai: activeLai,
            overstoryCoverFrac: overstoryCover,
            canopyInterceptionFrac: totalInterception,
            canopyTransmittance: overstoryTrans,
            groundWindMultiplier: windMult,
            bareGroundFrac: totalTrans,
            rainInterceptionCapacityMeters: rainCap,
            snowInterceptionCapacityMeters: snowCap,
            canopyConductanceMps: canopyConductanceMps ?? ConductanceMps.Zero,
            daysSinceRain: daysSinceRain ?? Fraction.Zero);
    }
}

/// <summary>
/// Dynamic per-sub-cell vegetation coupling provider allowing <c>EcohydrologyField</c>
/// (or scenario fixtures) to supply live phenology, LAI, transmittance, and drying state
/// on each canonical hydrology tick.
/// </summary>
public delegate SubCellVegetationCoupling SubCellVegetationCouplingProvider(
    int worldSubX,
    int worldSubZ,
    WorldTimeSeconds tickStartTime,
    Fraction soilSaturationFrac);

/// <summary>Instantaneous meteorological forcing for a 64 m sub-cell or basin pond.</summary>
public readonly struct WatershedWeatherForcing
{
    private static readonly Fraction MmPerHourToMps = Fraction.Of(0.001 / 3600.0);

    public TempC AirTempC { get; }
    public Fraction RelativeHumidityFrac { get; }
    public IrradianceWPerM2 SolarIrradianceWPerM2 { get; }
    public SpeedMps RainRateMps { get; }
    public SpeedMps SnowSweRateMps { get; }
    public SpeedMps WindSpeedMps { get; }
    public Fraction CloudCoverFrac { get; }

    public WatershedWeatherForcing(
        TempC airTempC,
        Fraction relativeHumidityFrac,
        IrradianceWPerM2 solarIrradianceWPerM2,
        SpeedMps rainRateMps,
        SpeedMps snowSweRateMps,
        SpeedMps windSpeedMps,
        Fraction cloudCoverFrac)
    {
        AirTempC = airTempC;
        RelativeHumidityFrac = relativeHumidityFrac.Limit01();
        SolarIrradianceWPerM2 = solarIrradianceWPerM2;
        RainRateMps = rainRateMps;
        SnowSweRateMps = snowSweRateMps;
        WindSpeedMps = windSpeedMps;
        CloudCoverFrac = cloudCoverFrac.Limit01();
    }

    /// <summary>Converts a stateless <see cref="RockiesWeatherSample"/> into SI watershed forcing.</summary>
    public static WatershedWeatherForcing FromRockiesSample(in RockiesWeatherSample sample)
    {
        IrradianceWPerM2 solar = IrradianceWPerM2.WPerM2(Fraction.Max(Fraction.Zero, sample.SolarRadiationWPerM2));
        SpeedMps rain = SpeedMps.Mps(Fraction.Max(Fraction.Zero, sample.RainRateMmPerHour) * MmPerHourToMps);
        SpeedMps snow = SpeedMps.Mps(Fraction.Max(Fraction.Zero, sample.SnowSweRateMmPerHour) * MmPerHourToMps);

        return new WatershedWeatherForcing(
            airTempC: sample.AirTempC,
            relativeHumidityFrac: sample.RelativeHumidityFrac,
            solarIrradianceWPerM2: solar,
            rainRateMps: rain,
            snowSweRateMps: snow,
            windSpeedMps: sample.WindSpeedMps,
            cloudCoverFrac: sample.CloudCoverFrac);
    }
}

/// <summary>Pure deterministic weather sampler evaluated at signed <see cref="WorldTimeSeconds"/>.</summary>
public delegate WatershedWeatherForcing WatershedWeatherSampler(
    Meter xMeters,
    Meter zMeters,
    Meter elevAslMeters,
    WorldTimeSeconds worldTime,
    Fraction normalXFrac,
    Fraction normalYFrac,
    Fraction normalZFrac);

/// <summary>Standard pure deterministic weather sampler adapters.</summary>
public static class WatershedWeatherSamplers
{
    /// <summary>
    /// Wraps <see cref="RockiesWeatherModel.SampleAt(Meter, Meter, Meter, WorldTimeSeconds, Fraction, Fraction, Fraction)"/>
    /// as a stateless, thread-safe <see cref="WatershedWeatherSampler"/> supporting unclamped negative pre-Day-0 timestamps.
    /// </summary>
    public static WatershedWeatherSampler FromRockiesModel(RockiesWeatherModel weatherModel)
    {
        if (weatherModel is null)
            throw new ArgumentNullException(nameof(weatherModel));

        return (x, z, elev, worldTime, nx, ny, nz) =>
        {
            RockiesWeatherSample sample = weatherModel.SampleAt(x, z, elev, worldTime, nx, ny, nz);
            return WatershedWeatherForcing.FromRockiesSample(in sample);
        };
    }
}

/// <summary>Open-channel hydraulic geometry solved from discharge and bed slope.</summary>
public readonly struct MountainHydraulicsSample
{
    public Meter WidthMeters { get; }
    public Meter DepthMeters { get; }
    public SpeedMps VelocityMps { get; }
    public SpeedMps CelerityMps { get; }

    public MountainHydraulicsSample(
        Meter widthMeters,
        Meter depthMeters,
        SpeedMps velocityMps,
        SpeedMps celerityMps)
    {
        WidthMeters = widthMeters;
        DepthMeters = depthMeters;
        VelocityMps = velocityMps;
        CelerityMps = celerityMps;
    }
}

/// <summary>
/// Reach-aggregated channel state for Todini (2007) storage-consistent Muskingum-Cunge flood-wave routing.
/// Owned strictly by one disjoint watershed sub-basin partition inside a 1,024 m macro-cell so reach
/// length L remains discovery-order invariant.
/// </summary>
public sealed class ChannelReachState
{
    public int ReachId { get; }
    public int PartitionId { get; }
    public Meter LengthMeters { get; }
    public ChannelSlope BedSlope { get; }
    public int DownstreamReachId { get; }
    public bool DrainsToPond { get; }
    public int PondIndex { get; }
    public int ExitSubCellLocalIdx { get; }

    public DischargeM3PerSec QOutInst { get; internal set; }
    public VolumeM3 ChannelStorage { get; internal set; }
    public DischargeM3PerSec LastStepMeanQ { get; internal set; }
    public SedimentFluxM3PerSec LastStepMeanQs { get; internal set; }
    public Fraction LastStepMinMuskingumWeight { get; internal set; }
    public int LastSubStepsUsed { get; internal set; }

    public ChannelReachState(
        int reachId,
        int partitionId,
        Meter lengthMeters,
        ChannelSlope bedSlope,
        int downstreamReachId = -1,
        bool drainsToPond = false,
        int pondIndex = -1,
        int exitSubCellLocalIdx = -1)
    {
        if (reachId < 0)
            throw new ArgumentOutOfRangeException(nameof(reachId), "ReachId must be non-negative.");
        if (partitionId < 0)
            throw new ArgumentOutOfRangeException(nameof(partitionId), "PartitionId must be non-negative.");
        if (lengthMeters <= Meter.Zero)
            throw new ArgumentOutOfRangeException(nameof(lengthMeters), "Reach length must be positive.");

        ReachId = reachId;
        PartitionId = partitionId;
        LengthMeters = lengthMeters;
        BedSlope = bedSlope;
        DownstreamReachId = downstreamReachId;
        DrainsToPond = drainsToPond;
        PondIndex = pondIndex;
        ExitSubCellLocalIdx = exitSubCellLocalIdx;
        LastStepMinMuskingumWeight = Fraction.One;
    }

    public void ResetVolatile()
    {
        QOutInst = DischargeM3PerSec.Zero;
        ChannelStorage = VolumeM3.Zero;
        LastStepMeanQ = DischargeM3PerSec.Zero;
        LastStepMeanQs = SedimentFluxM3PerSec.Zero;
        LastStepMinMuskingumWeight = Fraction.One;
        LastSubStepsUsed = 0;
    }
}

/// <summary>
/// Directed hydrologic link from a fixed exit sub-cell of an upstream disjoint sub-basin partition
/// into a downstream receiving partition (either across a 1,024 m macro-cell border or an internal
/// confluence boundary). Carries surface Q_out, lateral Darcy Q_sub,out, and sediment Q_s,out.
/// </summary>
public readonly struct SubBasinPartitionLink
{
    public MacroCellHydrologyState SourceCell { get; }
    public int SourcePartitionId { get; }
    public int SourceExitSubLocalIdx { get; }

    public MacroCellHydrologyState TargetCell { get; }
    public int TargetPartitionId { get; }
    public int TargetReachId { get; }
    public int TargetPondIndex { get; }
    public int TargetReceiveSubLocalIdx { get; }

    public bool IntoPondDirectly => TargetPondIndex >= 0;

    public SubBasinPartitionLink(
        MacroCellHydrologyState sourceCell,
        int sourcePartitionId,
        int sourceExitSubLocalIdx,
        MacroCellHydrologyState targetCell,
        int targetPartitionId,
        int targetReachId = -1,
        int targetPondIndex = -1,
        int targetReceiveSubLocalIdx = -1)
    {
        SourceCell = sourceCell ?? throw new ArgumentNullException(nameof(sourceCell));
        SourcePartitionId = sourcePartitionId;
        SourceExitSubLocalIdx = sourceExitSubLocalIdx;
        TargetCell = targetCell ?? throw new ArgumentNullException(nameof(targetCell));
        TargetPartitionId = targetPartitionId;
        TargetReachId = targetReachId;
        TargetPondIndex = targetPondIndex;
        TargetReceiveSubLocalIdx = targetReceiveSubLocalIdx;
    }
}

/// <summary>Exact cumulative water-volume conservation ledger for a partition or macro-cell.</summary>
public struct WatershedMassLedger
{
    public VolumeM3 InitialStorage;
    public VolumeM3 TotalPrecip;
    public VolumeM3 TotalCanopyEvapSublim;
    public VolumeM3 TotalBareSoilEvap;
    public VolumeM3 TotalTranspiration;
    public VolumeM3 TotalPondEvap;
    public VolumeM3 TotalSnowSublim;
    public VolumeM3 TotalBedSeepage;
    public VolumeM3 TotalUpstreamInflow;
    public VolumeM3 TotalExitOutflow;

    public VolumeM3 TotalEtAndEvap =>
        TotalCanopyEvapSublim + TotalBareSoilEvap + TotalTranspiration + TotalPondEvap;

    public void Reset()
    {
        InitialStorage = VolumeM3.Zero;
        TotalPrecip = VolumeM3.Zero;
        TotalCanopyEvapSublim = VolumeM3.Zero;
        TotalBareSoilEvap = VolumeM3.Zero;
        TotalTranspiration = VolumeM3.Zero;
        TotalPondEvap = VolumeM3.Zero;
        TotalSnowSublim = VolumeM3.Zero;
        TotalBedSeepage = VolumeM3.Zero;
        TotalUpstreamInflow = VolumeM3.Zero;
        TotalExitOutflow = VolumeM3.Zero;
    }
}

/// <summary>Aggregated domain water mass-conservation verification report.</summary>
public readonly struct WatershedMassBalanceReport
{
    public VolumeM3 InitialStorage { get; }
    public VolumeM3 FinalStorage { get; }
    public VolumeM3 TotalPrecip { get; }
    public VolumeM3 TotalCanopyEvapSublim { get; }
    public VolumeM3 TotalBareSoilEvap { get; }
    public VolumeM3 TotalTranspiration { get; }
    public VolumeM3 TotalPondEvap { get; }
    public VolumeM3 TotalEtAndEvap { get; }
    public VolumeM3 TotalSnowSublim { get; }
    public VolumeM3 TotalBedSeepage { get; }
    public VolumeM3 TotalDomainOutflow { get; }
    public VolumeM3 AbsResidual { get; }
    public Fraction RelativeError { get; }

    public WatershedMassBalanceReport(
        VolumeM3 initialStorage,
        VolumeM3 finalStorage,
        VolumeM3 totalPrecip,
        VolumeM3 totalCanopyEvapSublim,
        VolumeM3 totalBareSoilEvap,
        VolumeM3 totalTranspiration,
        VolumeM3 totalPondEvap,
        VolumeM3 totalSnowSublim,
        VolumeM3 totalBedSeepage,
        VolumeM3 totalDomainOutflow,
        VolumeM3 absResidual,
        Fraction relativeError)
    {
        InitialStorage = initialStorage;
        FinalStorage = finalStorage;
        TotalPrecip = totalPrecip;
        TotalCanopyEvapSublim = totalCanopyEvapSublim;
        TotalBareSoilEvap = totalBareSoilEvap;
        TotalTranspiration = totalTranspiration;
        TotalPondEvap = totalPondEvap;
        TotalEtAndEvap = totalCanopyEvapSublim + totalBareSoilEvap + totalTranspiration + totalPondEvap;
        TotalSnowSublim = totalSnowSublim;
        TotalBedSeepage = totalBedSeepage;
        TotalDomainOutflow = totalDomainOutflow;
        AbsResidual = absResidual;
        RelativeError = relativeError;
    }
}

/// <summary>Read-only point-in-time hydrological snapshot for a single 64 m unified sub-cell.</summary>
public readonly struct SubCellHydrologySnapshot
{
    public SubCellCoord Coord { get; }
    public int PartitionId { get; }
    public bool IsInitialized { get; }
    public WorldTimeSeconds LastUpdatedWorldTime { get; }
    public Meter CanopyWaterMeters { get; }
    public Meter SnowSweMeters { get; }
    public Meter SoilWaterMeters { get; }
    public Meter CumulativeInfiltrationMeters { get; }
    public Meter GroundwaterMeters { get; }
    public Fraction SoilSaturationFrac { get; }
    public Meter WaterTableDepthMeters { get; }
    public DischargeM3PerSec ReachDischargeM3PerSec { get; }
    public Meter PondStageMeters { get; }
    public Meter PondIceThicknessMeters { get; }
    public VolumeM3 PondVolumeM3 { get; }

    public SubCellHydrologySnapshot(
        SubCellCoord coord,
        int partitionId,
        bool isInitialized,
        WorldTimeSeconds lastUpdatedWorldTime,
        Meter canopyWaterMeters,
        Meter snowSweMeters,
        Meter soilWaterMeters,
        Meter cumulativeInfiltrationMeters,
        Meter groundwaterMeters,
        Fraction soilSaturationFrac,
        Meter waterTableDepthMeters,
        DischargeM3PerSec reachDischargeM3PerSec,
        Meter pondStageMeters,
        Meter pondIceThicknessMeters,
        VolumeM3 pondVolumeM3)
    {
        Coord = coord;
        PartitionId = partitionId;
        IsInitialized = isInitialized;
        LastUpdatedWorldTime = lastUpdatedWorldTime;
        CanopyWaterMeters = canopyWaterMeters;
        SnowSweMeters = snowSweMeters;
        SoilWaterMeters = soilWaterMeters;
        CumulativeInfiltrationMeters = cumulativeInfiltrationMeters;
        GroundwaterMeters = groundwaterMeters;
        SoilSaturationFrac = soilSaturationFrac;
        WaterTableDepthMeters = waterTableDepthMeters;
        ReachDischargeM3PerSec = reachDischargeM3PerSec;
        PondStageMeters = pondStageMeters;
        PondIceThicknessMeters = pondIceThicknessMeters;
        PondVolumeM3 = pondVolumeM3;
    }
}
