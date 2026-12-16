using System;
using System.Collections.Generic;
using System.Runtime.CompilerServices;

namespace MikeSurvival.Model;

/// <summary>
/// Deterministic global identifier for a natural sub-basin inside <see cref="UnifiedWatershedPartition"/>,
/// canonically packed from its L3 (54 m) pour-point lattice coordinates (worldIz, worldIx).
/// </summary>
public readonly struct UnifiedSubBasinId : IEquatable<UnifiedSubBasinId>, IComparable<UnifiedSubBasinId>
{
    public long Value { get; }
    public bool IsValid => Value != 0L;

    private UnifiedSubBasinId(long value) => Value = value;

    public static UnifiedSubBasinId FromRaw(long value) => new(value);

    /// <summary>Packs canonical L3 (54 m) pour-point coordinates into a unique non-zero deterministic ID.</summary>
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

/// <summary>A 2 m boundary parent and the surveyed control across one cardinal face.</summary>
public readonly record struct UnifiedOutletFace(
    int LogicalCell, int StepX, int StepZ, Meter? ControlAslMeters, Meter ControlDistanceMeters)
{
    /// <summary>Adjacent parent in the logical rectangle, or -1 outside it or for a distributed drain.</summary>
    public int ReceiverCell(int width, int height)
    {
        if (StepX == 0 && StepZ == 0) return -1;
        int x = LogicalCell % width + StepX, z = LogicalCell / width + StepZ;
        return (uint)x < width && (uint)z < height ? z * width + x : -1;
    }
}

/// <summary>
/// One connected solve on the 2 m grid. The outlet faces describe its
/// open boundary. Hydraulic experiments may also use a closed domain.
/// </summary>
public sealed class UnifiedSubBasinDescriptor
{
    public UnifiedSubBasinId Id { get; }
    public Meter OriginXMeters { get; }
    public Meter OriginZMeters { get; }
    public int GridWidth { get; }
    public int GridHeight { get; }
    public Meter CellSizeMeters { get; }
    public AreaM2 DrainageAreaM2 { get; }
    public AreaM2 TotalUpstreamDrainageAreaM2 { get; }
    public DischargeM3PerSec TotalBankfullRunoffM3PerSec { get; }
    public long InBasinCellCount { get; }
    public long TotalGridCellCount => (long)GridWidth * GridHeight;
    public int PourPointCellX { get; }
    public int PourPointCellZ { get; }
    public Meter MinElevAslMeters { get; }
    public Meter MaxElevAslMeters { get; }
    public Meter PourPointElevAslMeters { get; }
    public IReadOnlyList<UnifiedOutletFace> OutletFaces { get; private set; }
    public int[] OutflowCells
    {
        get
        {
            var indices = new int[OutletFaces.Count];
            for (int i = 0; i < indices.Length; i++) indices[i] = OutletFaces[i].LogicalCell;
            return indices;
        }
    }

    private UnifiedOutletFace SingleOutlet => OutletFaces.Count switch
    {
        0 => default,
        1 => OutletFaces[0],
        _ => throw new InvalidOperationException("Read each exterior control from OutletFaces.")
    };
    public Meter? OutletControlAslMeters => SingleOutlet.ControlAslMeters;
    public Meter OutletControlDistanceMeters => SingleOutlet.ControlDistanceMeters;
    public int OutletStepX => SingleOutlet.StepX;
    public int OutletStepZ => SingleOutlet.StepZ;

    public long PourPointL3Ix { get; }
    public long PourPointL3Iz { get; }
    public long MinL3Ix { get; }
    public long MaxL3Ix { get; }
    public long MinL3Iz { get; }
    public long MaxL3Iz { get; }
    public long OriginL3Ix { get; }
    public long OriginL3Iz { get; }
    public (long Ix, long Iz)[] InteriorL3Cells { get; }
    public (long X,long Z)? PublicationSector { get; private set; }

    public UnifiedSubBasinDescriptor ForPublicationIn(long sectorX,long sectorZ)
    {
        if (WorldGrid.ParentCoord(PourPointL3Ix,WorldGrid.LevelsL7ToL3)!=sectorX || WorldGrid.ParentCoord(PourPointL3Iz,WorldGrid.LevelsL7ToL3)!=sectorZ ||
            Id!=UnifiedSubBasinId.FromPourPoint(PourPointL3Ix,PourPointL3Iz))
            throw new ArgumentException("An outlet can only publish in its own L7 core.");
        if (PublicationSector==(sectorX,sectorZ)) return this;
        var copy = (UnifiedSubBasinDescriptor)MemberwiseClone();
        copy.PublicationSector = (sectorX, sectorZ);
        return copy;
    }

    // An exterior control ceases to be a boundary when both columns belong
    // to the solve. The ordinary face then responds to the two evolving beds.
    internal UnifiedSubBasinDescriptor ResolveBoundary(Func<int, bool> represented)
    {
        List<UnifiedOutletFace>? remaining = null;
        for (int i = 0; i < OutletFaces.Count; i++)
        {
            var face = OutletFaces[i];
            if (!represented(face.LogicalCell))
                throw new InvalidOperationException($"Missing outlet parent in {Id}.");
            int neighbor = face.ReceiverCell(GridWidth, GridHeight);
            if (neighbor < 0 || !represented(neighbor)) continue;
            remaining ??= new List<UnifiedOutletFace>(OutletFaces);
            remaining.Remove(face);
        }
        if (remaining == null) return this;
        var copy = (UnifiedSubBasinDescriptor)MemberwiseClone();
        copy.OutletFaces = remaining.AsReadOnly();
        return copy;
    }

    public UnifiedSubBasinDescriptor(
        UnifiedSubBasinId id,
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
        long minL3Ix = 0L,
        long maxL3Ix = 0L,
        long minL3Iz = 0L,
        long maxL3Iz = 0L,
        long originL3Ix = 0L,
        long originL3Iz = 0L,
        (long Ix, long Iz)[]? interiorL3Cells = null,
        long pourPointL3Ix = 0L,
        long pourPointL3Iz = 0L,
        DischargeM3PerSec totalBankfullRunoffM3PerSec = default,
        int[]? outflowCells = null,
        Meter? outletControlAslMeters = null, Meter outletControlDistanceMeters = default,
        int outletStepX = 0, int outletStepZ = 0, (long X,long Z)? publicationSector = null,
        UnifiedOutletFace[]? outletFaces = null)
    {
        Id = id;
        OriginXMeters = originXMeters;
        OriginZMeters = originZMeters;
        GridWidth = gridWidth;
        GridHeight = gridHeight;
        CellSizeMeters = cellSizeMeters;
        DrainageAreaM2 = drainageAreaM2;
        TotalUpstreamDrainageAreaM2 = totalUpstreamDrainageAreaM2;
        TotalBankfullRunoffM3PerSec = totalBankfullRunoffM3PerSec;
        InBasinCellCount = inBasinCellCount;
        PourPointCellX = pourPointCellX;
        PourPointCellZ = pourPointCellZ;
        MinElevAslMeters = minElevAslMeters;
        MaxElevAslMeters = maxElevAslMeters;
        PourPointElevAslMeters = pourPointElevAslMeters;
        PublicationSector = publicationSector;
        if (outletFaces != null && (outflowCells != null || outletControlAslMeters.HasValue ||
            outletControlDistanceMeters != Meter.Zero || outletStepX != 0 || outletStepZ != 0))
            throw new ArgumentException("Supply a single description of the open boundary.");

        var faces = outletFaces != null ? (UnifiedOutletFace[])outletFaces.Clone()
            : Array.ConvertAll(outflowCells ?? new[] { checked(pourPointCellZ * gridWidth + pourPointCellX) },
                cell => new UnifiedOutletFace(cell, outletStepX, outletStepZ, outletControlAslMeters, outletControlDistanceMeters));
        Array.Sort(faces, (a, b) => a.LogicalCell.CompareTo(b.LogicalCell));
        for (int i = 0; i < faces.Length; i++)
        {
            var face = faces[i];
            if ((uint)face.LogicalCell >= (long)gridWidth * gridHeight ||
                (i > 0 && faces[i-1].LogicalCell == face.LogicalCell))
                throw new ArgumentException("Each outlet requires its own valid parent.");
            bool directed = face.StepX != 0 || face.StepZ != 0;
            if (directed && Math.Abs((long)face.StepX) + Math.Abs((long)face.StepZ) != 1)
                throw new ArgumentException("An outlet face must be cardinal.");
            if (face.ControlAslMeters is Meter height
                ? !height.IsFinite() || !face.ControlDistanceMeters.IsFinite() || face.ControlDistanceMeters <= Meter.Zero
                : face.ControlDistanceMeters != Meter.Zero)
                throw new ArgumentException("Invalid exterior control height or distance.");
            if ((outletFaces != null || faces.Length > 1) && (!directed || !face.ControlAslMeters.HasValue))
                throw new ArgumentException("Every surveyed face needs a direction, height and distance.");
        }
        OutletFaces = Array.AsReadOnly(faces);
        MinL3Ix = minL3Ix;
        MaxL3Ix = maxL3Ix;
        MinL3Iz = minL3Iz;
        MaxL3Iz = maxL3Iz;
        OriginL3Ix = originL3Ix;
        OriginL3Iz = originL3Iz;
        InteriorL3Cells = interiorL3Cells ?? Array.Empty<(long, long)>();
        PourPointL3Ix = pourPointL3Ix;
        PourPointL3Iz = pourPointL3Iz;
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
/// Immutable static physical properties for one 2 m cell in the unified full-watershed grid.
/// </summary>
public readonly struct UnifiedCell2mStatic
{
    public Meter ElevAslMeters { get; }
    public Meter RegolithDepthMeters { get; }
    public Meter D50Meters { get; }
    public Fraction NormalX { get; }
    public Fraction NormalY { get; }
    public Fraction NormalZ { get; }
    public Fraction CanopyShadeFrac { get; }
    public Fraction CanopySnowPassFrac { get; }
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
        LeafAreaIndex treeLai,
        Meter rootDepthMeters,
        bool inBasin,
        Meter d50Meters)
    {
        if (inBasin && d50Meters <= Meter.Zero) throw new ArgumentOutOfRangeException(nameof(d50Meters));
        D50Meters = d50Meters;
        ElevAslMeters = elevAslMeters;
        RegolithDepthMeters = Meter.Max(Meter.Zero, regolithDepthMeters);
        NormalX = normalX;
        NormalY = normalY;
        NormalZ = normalZ;
        CanopyShadeFrac = canopyShadeFrac.Limit01();
        CanopySnowPassFrac = canopySnowPassFrac.Limit01();
        TreeLai = LeafAreaIndex.Max(LeafAreaIndex.Zero, treeLai);
        RootDepthMeters = Meter.Max(Meter.Zero, rootDepthMeters);
        InBasin = inBasin;
    }

    public UnifiedCell2mStatic WithElevAslMeters(Meter newElevAslMeters)
        => new(
            newElevAslMeters,
            RegolithDepthMeters,
            NormalX, NormalY, NormalZ,
            CanopyShadeFrac, CanopySnowPassFrac,
            TreeLai, RootDepthMeters, InBasin, D50Meters);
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
    public Meter IceThicknessMeters { get; }

    public UnifiedCell2mDynamic(
        Meter sweMeters,
        Meter soilWaterMeters,
        Meter surfaceDepthMeters,
        Meter cumInfilMeters,
        Fraction qxM2PerSec,
        Fraction qzM2PerSec,
        Meter canopyStoreMeters,
        Meter lossAccumMeters, Meter iceThicknessMeters = default)
    {
        // Meter comparisons round to a micrometre. Preserve smaller positive
        // films and loss terms across GPU readback and initial-state upload.
        static Meter Nonnegative(Meter value) =>
            value.Meters() < Fraction.Zero ? Meter.Zero : value;
        SweMeters = Nonnegative(sweMeters);
        SoilWaterMeters = Nonnegative(soilWaterMeters);
        SurfaceDepthMeters = Nonnegative(surfaceDepthMeters);
        CumInfilMeters = Nonnegative(cumInfilMeters);
        QxM2PerSec = qxM2PerSec;
        QzM2PerSec = qzM2PerSec;
        CanopyStoreMeters = Nonnegative(canopyStoreMeters);
        LossAccumMeters = Nonnegative(lossAccumMeters);
        IceThicknessMeters = Nonnegative(iceThicknessMeters);
    }

    public static UnifiedCell2mDynamic Dry => default;
}

/// <summary>
/// Pre-Day-1 climate-year summary per 2 m cell feeding 300-year <see cref="EcohydrologySpinupEngine"/>
/// site moisture, snow-free growing season, and standing-water exclusion.
/// </summary>
public readonly struct UnifiedCell2mClimateSummary
{
    public bool HasObservation { get; }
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
        HasObservation = true;
        StandingWaterFrac = standingWaterFrac.Limit01();
    }
}

/// <summary>
/// Populated static 2 m grid for a single sub-basin, ready for direct upload to GPU VRAM or C# reference solving.
/// </summary>
public sealed class UnifiedBasinStaticGrid
{
    public UnifiedSubBasinDescriptor Descriptor { get; }
    private const int PageSide = UnifiedWatershedConstants.Cells2mPerL3;
    private const int PageSize = PageSide * PageSide;
    private readonly UnifiedCell2mStatic[]? _dense;
    private readonly Func<int,UnifiedCell2mStatic>? _sample;
    public UnifiedCell2mStatic[] Cells => _dense ?? throw new InvalidOperationException(
        "A watershed uses survey pages. Access the packed field through GetCell.");
    public int[] Directory { get; } = Array.Empty<int>();
    public int Count => _dense?.Length ?? checked(Descriptor.InteriorL3Cells.Length * PageSize);
    public UnifiedCell2mStatic GetCell(int packedIndex)
        => _dense != null ? _dense[packedIndex] : _sample!(packedIndex);

    [MethodImpl(MethodImplOptions.AggressiveInlining)]
    public int Pack(int logical)
    {
        if ((uint)logical >= (uint)(GridWidth * GridHeight)) return -1;
        if (Directory.Length == 0) return logical;
        int x = logical % GridWidth, z = logical / GridWidth;
        int pitch = (GridWidth + PageSide - 1) / PageSide;
        int start = Directory[(z / PageSide)*pitch + x / PageSide];
        return start == 0 ? -1 : start - 1 + (z % PageSide)*PageSide + x % PageSide;
    }

    [MethodImpl(MethodImplOptions.AggressiveInlining)]
    public int Logical(int packedIndex)
    {
        if ((uint)packedIndex >= (uint)Count) return -1;
        if (Directory.Length == 0) return packedIndex;
        var (ix, iz) = Descriptor.InteriorL3Cells[packedIndex / PageSize];
        int x = (int)(ix - Descriptor.OriginL3Ix)*PageSide + packedIndex % PageSide;
        int z = (int)(iz - Descriptor.OriginL3Iz)*PageSide + packedIndex / PageSide % PageSide;
        return z*GridWidth + x;
    }

    internal UnifiedBasinStaticGrid(UnifiedSubBasinDescriptor descriptor, RefinedBed columns,
        Func<UnifiedBasinStaticGrid,int,UnifiedCell2mStatic> sample)
    {
        Descriptor = descriptor;
        Columns = columns;
        _sample = i => sample(this,i);
        int pitch = (GridWidth + PageSide - 1) / PageSide;
        Directory = new int[checked(pitch * ((GridHeight + PageSide - 1) / PageSide))];
        if (Count == 0 || Count != descriptor.InBasinCellCount)
            throw new ArgumentException("Watershed area and routing page count disagree.");
        for (int i = 0; i < descriptor.InteriorL3Cells.Length; ++i)
        {
            var (ix, iz) = descriptor.InteriorL3Cells[i];
            int x = checked((int)(ix - descriptor.OriginL3Ix)), z = checked((int)(iz - descriptor.OriginL3Iz));
            if ((uint)x >= GridWidth/PageSide || (uint)z >= GridHeight/PageSide || Directory[z*pitch+x] != 0)
                throw new ArgumentException("Invalid or duplicated routing page.");
            Directory[z*pitch+x] = checked(i*PageSize + 1);
        }
        Descriptor = descriptor.ResolveBoundary(index => Pack(index) >= 0);
    }
    public RefinedBed Columns { get; }
    public IReadOnlyList<GeologyBuriedBoulder> SurfaceBlocks { get; internal set; } = Array.Empty<GeologyBuriedBoulder>();
    public int[] OutletIndices => Descriptor.OutflowCells;

    public int GridWidth => Descriptor.GridWidth;
    public int GridHeight => Descriptor.GridHeight;

    public UnifiedBasinStaticGrid(UnifiedSubBasinDescriptor descriptor, UnifiedCell2mStatic[] cells, RefinedBed? columns = null)
    {
        Columns = columns ?? RefinedBed.Empty;
        Descriptor = descriptor ?? throw new ArgumentNullException(nameof(descriptor));
        _dense = cells ?? throw new ArgumentNullException(nameof(cells));

        if (cells.Length != descriptor.GridWidth * descriptor.GridHeight)
            throw new ArgumentException("Static cell array length must match GridWidth * GridHeight.", nameof(cells));

        Descriptor = descriptor.ResolveBoundary(index => (uint)index < cells.Length && cells[index].InBasin);
    }
}

/// <summary>
/// Authoritative 2 m unified full-watershed hydrology source implemented by
/// Godot's <c>GpuWatershedCompute</c> (published resident basins). Attached to <see cref="TerrainField"/> via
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

    /// <summary>
    /// Interpolated water-surface stage eta (elevation ASL): wet-corner bilinear mean of the cell stages (bed + depth).
    /// False when every bilinear corner is dry. Depth at the sample point is <c>max(0, eta - bed)</c>.
    /// </summary>
    bool TrySampleSurfaceStageAt(
        Meter xMeters,
        Meter zMeters,
        out Meter waterSurfaceAslMeters);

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
/// Single source of truth for physical constants shared with Vulkan GLSL <c>watershed_2m_*.glsl</c> compute kernels.
/// Anchored to published Colorado Front Range / Gordon Gulch CZO science (Rawls et al. 1983,
/// Hock 1999, Hood et al. 1999, Jarrett 1984).
/// </summary>
public static class UnifiedWatershedConstants
{
    // Spatial discretization (rooted in centered 3x3 WorldGrid: L0 = 2 m, L3 = 54 m = 27x27 L0)
    public static readonly Meter CellSizeMeters = WorldGrid.L0Meters;
    public static readonly AreaM2 CellAreaM2 = WorldGrid.L0AreaM2;
    public static readonly Meter MacroCellSizeMeters = WorldGrid.L3Meters;
    public const int Cells2mPerL3 = WorldGrid.Cells2mPerL3;
    public const int TileSize = 16; // 16 x 16 = 256 2m cells (32 x 32 m) per GPU active tile

    // Canonical time stepping
    public static readonly WorldSeconds CanonicalVerticalDtSec = WorldSeconds.Seconds(60.0);
    public static readonly WorldSeconds CanonicalSweSubDtSec = WorldSeconds.Seconds(0.0625);
    public const int CanonicalSweSubStepsPerMinute = 960;

    // Sandy-loam Colorado Front Range regolith (Rawls et al. 1983: theta_e = 0.412, theta_fc = 0.207, theta_wp = 0.095)
    public static readonly Fraction ThetaE = Fraction.Of(0.412);
    public static readonly Fraction ThetaFc = Fraction.Of(0.207);
    public static readonly Fraction ThetaWp = Fraction.Of(0.095);
    public static readonly Fraction SFc = Fraction.Of(0.207 / 0.412); // 0.502427184466...
    public static readonly Fraction SWp = Fraction.Of(0.095 / 0.412); // 0.230582524272...
    public static readonly SpeedMps KsMps = SpeedMps.Mps(Fraction.Of(0.0109 / 3600.0)); // 10.9 mm/hr
    public static readonly Meter PsiF = Meter.Create(0.1101); // Green-Ampt wetting-front suction head (m)
    public static readonly SpeedMps DarcyLateralK = SpeedMps.Mps(Fraction.Of(1.0 / 3600.0)); // [D] Uniform effective lateral conductivity, 1 m/h (design/groundwater.md)

    // Surface hydraulics (Jarrett 1984 Rocky Mountain mountain streams & vegetated slopes)
    public static readonly ManningRoughness ManningN = ManningRoughness.Of(Fraction.Of(0.045));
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
    public static readonly Meter CanopyStoragePerLaiMeters = Meter.Create(0.0002); // 0.20 mm / LAI
    public static readonly Fraction PriestleyTaylorAlpha = Fraction.Of(1.26);
}
