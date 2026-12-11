using System;
using System.Collections.Generic;
using System.Runtime.CompilerServices;

namespace MikeSurvival.Model;

/// <summary>
/// Deterministic global identifier for a natural sub-basin inside <see cref="UnifiedWatershedPartition"/>,
/// canonically packed from its 64 m pour-point lattice coordinates (worldIz, worldIx).
/// </summary>
public readonly struct UnifiedSubBasinId : IEquatable<UnifiedSubBasinId>, IComparable<UnifiedSubBasinId>
{
    public static UnifiedSubBasinId None => default;

    public long Value { get; }
    public bool IsValid => Value != 0L;

    private UnifiedSubBasinId(long value) => Value = value;

    public static UnifiedSubBasinId FromRaw(long value) => new(value);

    /// <summary>Packs canonical 64 m pour-point coordinates into a unique non-zero deterministic ID.</summary>
    public static UnifiedSubBasinId FromPourPoint(long pourGlobalIx, long pourGlobalIz)
    {
        unchecked
        {
            long packed = ((pourGlobalIz & 0x7FFFFFFFL) << 32) | (pourGlobalIx & 0xFFFFFFFFL);
            // Guarantee non-zero even if pour point is exactly (0, 0).
            if (packed == 0L) packed = long.MinValue;
            return new UnifiedSubBasinId(packed);
        }
    }

    public bool Equals(UnifiedSubBasinId other) => Value == other.Value;
    public override bool Equals(object? obj) => obj is UnifiedSubBasinId other && Value == other.Value;
    public override int GetHashCode() => Value.GetHashCode();
    public int CompareTo(UnifiedSubBasinId other) => Value.CompareTo(other.Value);
    public static bool operator ==(UnifiedSubBasinId a, UnifiedSubBasinId b) => a.Value == b.Value;
    public static bool operator !=(UnifiedSubBasinId a, UnifiedSubBasinId b) => a.Value != b.Value;
    public override string ToString() => IsValid ? $"SubBasin({Value:X})" : "SubBasin(None)";
}

/// <summary>
/// Exact 2 m grid cell where an upstream sub-basin's pour-point throat enters a downstream sub-basin.
/// </summary>
public readonly struct UnifiedUpstreamEntryCell
{
    public int CellX { get; }
    public int CellZ { get; }
    public UnifiedSubBasinId UpstreamId { get; }

    public UnifiedUpstreamEntryCell(int cellX, int cellZ, UnifiedSubBasinId upstreamId)
    {
        CellX = cellX;
        CellZ = cellZ;
        UpstreamId = upstreamId;
    }
}

/// <summary>
/// Canonical immutable descriptor of one natural ridgeline/junction-bounded sub-basin
/// in the unified 2 m full-watershed hydrology engine.
/// </summary>
public sealed class UnifiedSubBasinDescriptor
{
    public UnifiedSubBasinId Id { get; }
    public UnifiedSubBasinId DownstreamSubBasinId { get; }
    public Meter OriginXMeters { get; }
    public Meter OriginZMeters { get; }
    public int GridWidth { get; }
    public int GridHeight { get; }
    public Meter CellSizeMeters { get; }
    public AreaM2 DrainageAreaM2 { get; }
    public AreaM2 TotalUpstreamDrainageAreaM2 { get; }
    public long InBasinCellCount { get; }
    public long TotalGridCellCount => (long)GridWidth * GridHeight;
    public int PourPointCellX { get; }
    public int PourPointCellZ { get; }
    public Meter MinElevAslMeters { get; }
    public Meter MaxElevAslMeters { get; }
    public Meter PourPointElevAslMeters { get; }
    public UnifiedSubBasinId[] UpstreamSubBasinIds { get; }
    public UnifiedUpstreamEntryCell[] UpstreamEntryCells { get; }

    internal long MinMacroIx { get; }
    internal long MaxMacroIx { get; }
    internal long MinMacroIz { get; }
    internal long MaxMacroIz { get; }
    internal long OriginMacroIx { get; }
    internal long OriginMacroIz { get; }
    internal (long Ix, long Iz)[] InteriorMacroCells64 { get; }

    public UnifiedSubBasinDescriptor(
        UnifiedSubBasinId id,
        UnifiedSubBasinId downstreamSubBasinId,
        Meter originXMeters,
        Meter originZMeters,
        int gridWidth,
        int gridHeight,
        Meter cellSizeMeters,
        AreaM2 drainageAreaM2,
        AreaM2 totalUpstreamDrainageAreaM2,
        long inBasinCellCount,
        int pourPointCellX,
        int pourPointCellZ,
        Meter minElevAslMeters,
        Meter maxElevAslMeters,
        Meter pourPointElevAslMeters,
        UnifiedSubBasinId[] upstreamSubBasinIds,
        UnifiedUpstreamEntryCell[] upstreamEntryCells,
        long minMacroIx = 0L,
        long maxMacroIx = 0L,
        long minMacroIz = 0L,
        long maxMacroIz = 0L,
        long originMacroIx = 0L,
        long originMacroIz = 0L,
        (long Ix, long Iz)[]? interiorMacroCells64 = null)
    {
        Id = id;
        DownstreamSubBasinId = downstreamSubBasinId;
        OriginXMeters = originXMeters;
        OriginZMeters = originZMeters;
        GridWidth = gridWidth;
        GridHeight = gridHeight;
        CellSizeMeters = cellSizeMeters;
        DrainageAreaM2 = drainageAreaM2;
        TotalUpstreamDrainageAreaM2 = totalUpstreamDrainageAreaM2;
        InBasinCellCount = inBasinCellCount;
        PourPointCellX = pourPointCellX;
        PourPointCellZ = pourPointCellZ;
        MinElevAslMeters = minElevAslMeters;
        MaxElevAslMeters = maxElevAslMeters;
        PourPointElevAslMeters = pourPointElevAslMeters;
        UpstreamSubBasinIds = upstreamSubBasinIds ?? Array.Empty<UnifiedSubBasinId>();
        UpstreamEntryCells = upstreamEntryCells ?? Array.Empty<UnifiedUpstreamEntryCell>();
        MinMacroIx = minMacroIx;
        MaxMacroIx = maxMacroIx;
        MinMacroIz = minMacroIz;
        MaxMacroIz = maxMacroIz;
        OriginMacroIx = originMacroIx;
        OriginMacroIz = originMacroIz;
        InteriorMacroCells64 = interiorMacroCells64 ?? Array.Empty<(long, long)>();
    }

    [MethodImpl(MethodImplOptions.AggressiveInlining)]
    public Meter CellCenterWorldXMeters(int cellX)
        => OriginXMeters + CellSizeMeters * (Fraction.Of(cellX) + Fraction.Of(0.5));

    [MethodImpl(MethodImplOptions.AggressiveInlining)]
    public Meter CellCenterWorldZMeters(int cellZ)
        => OriginZMeters + CellSizeMeters * (Fraction.Of(cellZ) + Fraction.Of(0.5));

    [MethodImpl(MethodImplOptions.AggressiveInlining)]
    public bool TryWorldToCell(Meter worldXMeters, Meter worldZMeters, out int cellX, out int cellZ)
    {
        cellX = ((worldXMeters - OriginXMeters) / CellSizeMeters).FloorToInt();
        cellZ = ((worldZMeters - OriginZMeters) / CellSizeMeters).FloorToInt();
        return (uint)cellX < (uint)GridWidth && (uint)cellZ < (uint)GridHeight;
    }
}

/// <summary>
/// Canonical 1-minute indexed outflow hydrograph ring buffer recorded at a sub-basin's pour-point throat
/// for strictly downhill-only junction handoff to its downstream sub-basin.
/// </summary>
public sealed class SubBasinMouthHydrograph
{
    public const int DefaultCapacityMinutes = 20_160; // 14 full days at 1-minute canonical resolution

    private readonly DischargeM3PerSec[] _samples;
    private long _latestMinuteIndex;
    private long _earliestMinuteIndex;
    private bool _hasSamples;

    public UnifiedSubBasinId SourceSubBasinId { get; }
    public WorldSeconds StepIntervalSec { get; }
    public int CapacityMinutes => _samples.Length;
    public bool HasSamples => _hasSamples;
    public int SampleCount => _hasSamples ? (int)(_latestMinuteIndex - _earliestMinuteIndex + 1L) : 0;

    public WorldTimeSeconds EarliestTimeSec
        => _hasSamples ? WorldTimeSeconds.Seconds(StepIntervalSec.Seconds() * Fraction.Of((double)_earliestMinuteIndex)) : WorldTimeSeconds.Zero;

    public WorldTimeSeconds LatestTimeSec
        => _hasSamples ? WorldTimeSeconds.Seconds(StepIntervalSec.Seconds() * Fraction.Of((double)_latestMinuteIndex)) : WorldTimeSeconds.Zero;

    public SubBasinMouthHydrograph(
        UnifiedSubBasinId sourceSubBasinId,
        int capacityMinutes = DefaultCapacityMinutes)
    {
        if (capacityMinutes <= 0)
            throw new ArgumentOutOfRangeException(nameof(capacityMinutes), "Hydrograph ring capacity must be positive.");

        SourceSubBasinId = sourceSubBasinId;
        StepIntervalSec = UnifiedWatershedConstants.CanonicalVerticalDtSec;
        _samples = new DischargeM3PerSec[capacityMinutes];
        _latestMinuteIndex = 0L;
        _earliestMinuteIndex = 0L;
        _hasSamples = false;
    }

    public void Clear()
    {
        Array.Clear(_samples, 0, _samples.Length);
        _latestMinuteIndex = 0L;
        _earliestMinuteIndex = 0L;
        _hasSamples = false;
    }

    public void RecordOutflow(WorldTimeSeconds worldTimeSec, DischargeM3PerSec discharge)
    {
        long minuteIdx = ToCanonicalMinuteIndex(worldTimeSec);
        int slot = SlotForMinute(minuteIdx);
        _samples[slot] = discharge;

        if (!_hasSamples)
        {
            _hasSamples = true;
            _earliestMinuteIndex = minuteIdx;
            _latestMinuteIndex = minuteIdx;
            return;
        }

        if (minuteIdx > _latestMinuteIndex)
        {
            // Fill any skipped intermediate minutes conservatively with the previous slot value.
            DischargeM3PerSec prev = _samples[SlotForMinute(_latestMinuteIndex)];
            long gap = minuteIdx - _latestMinuteIndex;
            if (gap > 1L && gap < _samples.Length)
            {
                for (long m = _latestMinuteIndex + 1L; m < minuteIdx; m++)
                    _samples[SlotForMinute(m)] = prev;
            }
            _latestMinuteIndex = minuteIdx;
            long minRetained = _latestMinuteIndex - (_samples.Length - 1L);
            if (_earliestMinuteIndex < minRetained)
                _earliestMinuteIndex = minRetained;
        }
        else if (minuteIdx < _earliestMinuteIndex)
        {
            _earliestMinuteIndex = minuteIdx;
        }
    }

    /// <summary>
    /// Samples recorded outflow discharge at the given canonical world timestamp (linearly interpolated
    /// between adjacent 1-minute slots, clamping safely to earliest/latest retained boundary values).
    /// </summary>
    public DischargeM3PerSec SampleOutflow(WorldTimeSeconds worldTimeSec)
    {
        if (!_hasSamples)
            return DischargeM3PerSec.Zero;

        Fraction exactMin = worldTimeSec.Seconds() / StepIntervalSec.Seconds();
        if (exactMin <= Fraction.Of((double)_earliestMinuteIndex))
            return _samples[SlotForMinute(_earliestMinuteIndex)];
        if (exactMin >= Fraction.Of((double)_latestMinuteIndex))
            return _samples[SlotForMinute(_latestMinuteIndex)];

        long m0 = exactMin.FloorToLong();
        Fraction frac = (exactMin - Fraction.Of((double)m0)).Limit01();

        DischargeM3PerSec q0 = _samples[SlotForMinute(m0)];
        DischargeM3PerSec q1 = _samples[SlotForMinute(m0 + 1L)];
        Fraction qLerp = q0.CubicMetersPerSec() + (q1.CubicMetersPerSec() - q0.CubicMetersPerSec()) * frac;
        return DischargeM3PerSec.M3PerSec(Fraction.Max(Fraction.Zero, qLerp));
    }

    [MethodImpl(MethodImplOptions.AggressiveInlining)]
    private long ToCanonicalMinuteIndex(WorldTimeSeconds worldTimeSec)
        => (worldTimeSec.Seconds() / StepIntervalSec.Seconds()).FloorToLong();

    [MethodImpl(MethodImplOptions.AggressiveInlining)]
    private int SlotForMinute(long minuteIdx)
    {
        int cap = _samples.Length;
        int mod = (int)(minuteIdx % cap);
        return mod < 0 ? mod + cap : mod;
    }
}

/// <summary>
/// Immutable static physical properties for one 2 m cell in the unified full-watershed grid.
/// </summary>
public readonly struct UnifiedCell2mStatic
{
    public Meter ElevAslMeters { get; }
    public Meter RegolithDepthMeters { get; }
    public Fraction NormalX { get; }
    public Fraction NormalY { get; }
    public Fraction NormalZ { get; }
    public Fraction CanopyShadeFrac { get; }
    public Fraction CanopySnowPassFrac { get; }
    public Fraction WindDriftMultFrac { get; }
    public LeafAreaIndex TreeLai { get; }
    public Meter RootDepthMeters { get; }
    public bool InBasin { get; }

    public UnifiedCell2mStatic(
        Meter elevAslMeters,
        Meter regolithDepthMeters,
        Fraction normalX,
        Fraction normalY,
        Fraction normalZ,
        Fraction canopyShadeFrac,
        Fraction canopySnowPassFrac,
        Fraction windDriftMultFrac,
        LeafAreaIndex treeLai,
        Meter rootDepthMeters,
        bool inBasin)
    {
        ElevAslMeters = elevAslMeters;
        RegolithDepthMeters = Meter.Max(Meter.Zero, regolithDepthMeters);
        NormalX = normalX;
        NormalY = normalY;
        NormalZ = normalZ;
        CanopyShadeFrac = canopyShadeFrac.Limit01();
        CanopySnowPassFrac = canopySnowPassFrac.Limit01();
        WindDriftMultFrac = windDriftMultFrac.LimitTo(Fraction.Of(0.35), Fraction.Of(2.0));
        TreeLai = LeafAreaIndex.Max(LeafAreaIndex.Zero, treeLai);
        RootDepthMeters = Meter.Max(Meter.Zero, rootDepthMeters);
        InBasin = inBasin;
    }

    public UnifiedCell2mStatic WithElevAslMeters(Meter newElevAslMeters)
        => new(
            newElevAslMeters,
            RegolithDepthMeters,
            NormalX, NormalY, NormalZ,
            CanopyShadeFrac, CanopySnowPassFrac, WindDriftMultFrac,
            TreeLai, RootDepthMeters, InBasin);
}

/// <summary>
/// Canonical dynamic two-layer water &amp; snowpack state for one 2 m cell (1:1 parity with GPU dynamic SSBO).
/// </summary>
public readonly struct UnifiedCell2mDynamic
{
    public Meter SweMeters { get; }
    public Meter SoilWaterMeters { get; }
    public Meter SurfaceDepthMeters { get; }
    public Meter CumInfilMeters { get; }
    public Fraction QxM2PerSec { get; }
    public Fraction QzM2PerSec { get; }
    public Meter CanopyStoreMeters { get; }
    public Meter LossAccumMeters { get; }

    public UnifiedCell2mDynamic(
        Meter sweMeters,
        Meter soilWaterMeters,
        Meter surfaceDepthMeters,
        Meter cumInfilMeters,
        Fraction qxM2PerSec,
        Fraction qzM2PerSec,
        Meter canopyStoreMeters,
        Meter lossAccumMeters)
    {
        SweMeters = Meter.Max(Meter.Zero, sweMeters);
        SoilWaterMeters = Meter.Max(Meter.Zero, soilWaterMeters);
        SurfaceDepthMeters = Meter.Max(Meter.Zero, surfaceDepthMeters);
        CumInfilMeters = Meter.Max(Meter.Zero, cumInfilMeters);
        QxM2PerSec = qxM2PerSec;
        QzM2PerSec = qzM2PerSec;
        CanopyStoreMeters = Meter.Max(Meter.Zero, canopyStoreMeters);
        LossAccumMeters = Meter.Max(Meter.Zero, lossAccumMeters);
    }

    public static UnifiedCell2mDynamic Dry => default;
}

/// <summary>
/// Pre-Day-1 climate-year summary per 2 m cell feeding 300-year <see cref="EcohydrologySpinupEngine"/>
/// site moisture, snow-free growing season, and standing-water exclusion.
/// </summary>
public readonly struct UnifiedCell2mClimateSummary
{
    public Fraction MeanGrowingSeasonSoilSatFrac { get; }
    public Fraction MinSummerSoilSatFrac { get; }
    public Fraction SnowFreeDaysFrac { get; }
    public Fraction StandingWaterFrac { get; }

    public UnifiedCell2mClimateSummary(
        Fraction meanGrowingSeasonSoilSatFrac,
        Fraction minSummerSoilSatFrac,
        Fraction snowFreeDaysFrac,
        Fraction standingWaterFrac)
    {
        MeanGrowingSeasonSoilSatFrac = meanGrowingSeasonSoilSatFrac.Limit01();
        MinSummerSoilSatFrac = minSummerSoilSatFrac.Limit01();
        SnowFreeDaysFrac = snowFreeDaysFrac.Limit01();
        StandingWaterFrac = standingWaterFrac.Limit01();
    }
}

/// <summary>
/// Populated static 2 m grid for a single sub-basin, ready for direct upload to GPU VRAM or C# reference solving.
/// </summary>
public sealed class UnifiedBasinStaticGrid
{
    public UnifiedSubBasinDescriptor Descriptor { get; }
    public UnifiedCell2mStatic[] Cells { get; }

    public int GridWidth => Descriptor.GridWidth;
    public int GridHeight => Descriptor.GridHeight;

    public UnifiedBasinStaticGrid(UnifiedSubBasinDescriptor descriptor, UnifiedCell2mStatic[] cells)
    {
        Descriptor = descriptor ?? throw new ArgumentNullException(nameof(descriptor));
        Cells = cells ?? throw new ArgumentNullException(nameof(cells));
        if (cells.Length != descriptor.GridWidth * descriptor.GridHeight)
            throw new ArgumentException("Static cell array length must match GridWidth * GridHeight.", nameof(cells));
    }
}

/// <summary>
/// Authoritative 2 m unified full-watershed hydrology source implemented by both the C# reference
/// <see cref="UnifiedWatershedSolver"/> (headless/tests) and Godot's <c>GpuWatershedCompute</c>
/// (GPU local readback window). Attached to <see cref="TerrainField"/> via
/// <see cref="TerrainField.AttachUnified2mHydrology"/>.
/// </summary>
public interface IUnified2mHydrologySource
{
    bool TrySampleAt(
        Meter xMeters,
        Meter zMeters,
        out Meter snowSweMeters,
        out Fraction soilSaturationFrac,
        out Meter surfaceDepthMeters,
        out SpeedMps flowSpeedMps,
        out Fraction flowDirXFrac,
        out Fraction flowDirZFrac);

    bool TrySampleClimateSummary(
        Meter xMeters,
        Meter zMeters,
        out UnifiedCell2mClimateSummary summary);

    void ApplyTerrainDelta2m(
        Meter xMeters,
        Meter zMeters,
        Meter deltaElevMeters);
}

/// <summary>
/// Single source of truth for physical constants shared equation-for-equation between the C# reference
/// <c>UnifiedWatershedSolver</c> and Vulkan GLSL <c>watershed_2m_*.glsl</c> compute kernels.
/// Anchored to published Colorado Front Range / Gordon Gulch CZO science (Rawls et al. 1983,
/// Hock 1999, Hood et al. 1999, Jarrett 1984, Winstral et al. 2002).
/// </summary>
public static class UnifiedWatershedConstants
{
    // Spatial discretization
    public static readonly Meter CellSizeMeters = Meter.Create(2.0);
    public static readonly AreaM2 CellAreaM2 = AreaM2.SquareMeters(4.0);
    public static readonly Meter MacroCellSizeMeters = Meter.Create(64.0);
    public const int Cells2mPerMacro64 = 32;
    public const int TileSize = 16; // 16 x 16 = 256 2m cells (32 x 32 m) per GPU active tile

    // Canonical time stepping
    public static readonly WorldSeconds CanonicalVerticalDtSec = WorldSeconds.Seconds(60.0);
    public static readonly WorldSeconds CanonicalSweSubDtSec = WorldSeconds.Seconds(0.25);
    public const int CanonicalSweSubStepsPerMinute = 12;

    // Sandy-loam Colorado Front Range regolith (Rawls et al. 1983: theta_e = 0.412, theta_fc = 0.207)
    public static readonly Fraction ThetaE = Fraction.Of(0.412);
    public static readonly Fraction ThetaFc = Fraction.Of(0.207);
    public static readonly Fraction SFc = Fraction.Of(0.207 / 0.412); // 0.502427184466...
    public static readonly SpeedMps KsMps = SpeedMps.Mps(Fraction.Of(0.0109 / 3600.0)); // 10.9 mm/hr
    public static readonly Meter PsiF = Meter.Create(0.1101); // Green-Ampt wetting-front suction head (m)
    public static readonly SpeedMps DarcyLateralK = SpeedMps.Mps(Fraction.Of(1.0 / 3600.0)); // Gordon Gulch CZO macropore K_lat (1.0 m/hr)

    // Surface hydraulics (Jarrett 1984 Rocky Mountain mountain streams & vegetated slopes)
    public static readonly ManningRoughness ManningN = ManningRoughness.Of(Fraction.Of(0.055));
    public static readonly Fraction GravityMps2 = Fraction.Of(9.80665);
    public static readonly Meter SurfaceWetThresholdMeters = Meter.Create(1.0e-4);

    // Snowpack energy balance (Hock 1999 melt; Hood et al. 1999 Niwot Ridge sublimation)
    public static readonly DensityKgPerM3 SnowDensityKgM3 = DensityKgPerM3.KgPerM3(Fraction.Of(310.0));
    public static readonly DensityKgPerM3 WaterDensityKgM3 = DensityKgPerM3.KgPerM3(Fraction.Of(1000.0));
    public static readonly Fraction HockMeltFactor = Fraction.Of(4.5);              // mm / day / degC
    public static readonly Fraction HockRadiationMeltFactor = Fraction.Of(0.008);   // mm / day / degC / (W/m^2)
    public static readonly Fraction HoodSublimCoeff = Fraction.Of(0.95);            // mm / day / kPa
    public static readonly Fraction HoodSublimWindCoeff = Fraction.Of(0.45);        // (m/s)^-1
    public static readonly Fraction HoodSublimMaxMmPerDay = Fraction.Of(2.2);       // mm / day cap

    // Canopy interception & evapotranspiration
    public static readonly Meter CanopyStoragePerLaiMeters = Meter.Create(0.00025); // 0.25 mm / LAI
    public static readonly Fraction PriestleyTaylorAlpha = Fraction.Of(1.26);

    // Sub-basin natural partition sizing (guarantees < 750 MB dense 64 B/cell VRAM everywhere!)
    public static readonly AreaM2 SqMiAreaM2 = AreaM2.SquareMeters(2_589_988.110336);
    public static readonly AreaM2 PartitionMinAreaM2 = SqMiAreaM2 * Fraction.Of(1.8);
    public static readonly AreaM2 PartitionTargetAreaM2 = SqMiAreaM2 * Fraction.Of(4.5);
    public static readonly AreaM2 PartitionMaxAreaM2 = SqMiAreaM2 * Fraction.Of(8.5);
    public const long PartitionMaxBBox2mCells = 12_000_000L; // ~732 MB at 64 B/cell ping-pong
}
