using System;
using System.Collections.Generic;
using System.Runtime.CompilerServices;

namespace MikeSurvival.Model;

/// <summary>
/// Deterministic global identifier for a natural sub-basin inside <see cref="UnifiedWatershedPartition"/>,
/// canonically packed from its L3 (54 m) pour-point lattice coordinates (worldIz, worldIx).
/// Bit 63 is reserved for the (0, 0) sentinel (<see cref="long.MinValue"/>), giving a 31-bit signed
/// Z range [-2^30, 2^30 - 1] and 32-bit signed X range.
/// </summary>
public readonly struct UnifiedSubBasinId : IEquatable<UnifiedSubBasinId>, IComparable<UnifiedSubBasinId>
{
    private const long MinPourIz = -(1L << 30);
    private const long MaxPourIz = (1L << 30) - 1L;

    public long Value { get; }
    public bool IsValid => Value != 0L;

    private UnifiedSubBasinId(long value) => Value = value;

    public static UnifiedSubBasinId FromRaw(long value) => new(value);

    /// <summary>Packs canonical L3 (54 m) pour-point coordinates into a unique non-zero deterministic ID.</summary>
    public static UnifiedSubBasinId FromPourPoint(long pourGlobalIx, long pourGlobalIz)
    {
        if (pourGlobalIx < int.MinValue || pourGlobalIx > int.MaxValue)
            throw new ArgumentOutOfRangeException(nameof(pourGlobalIx), pourGlobalIx, "Pour-point L3 X index exceeds 32-bit packing range.");
        if (pourGlobalIz < MinPourIz || pourGlobalIz > MaxPourIz)
            throw new ArgumentOutOfRangeException(nameof(pourGlobalIz), pourGlobalIz, "Pour-point L3 Z index exceeds 31-bit signed packing range.");
        unchecked
        {
            long packed = ((pourGlobalIz & 0x7FFFFFFFL) << 32) | (pourGlobalIx & 0xFFFFFFFFL);
            // Bit 63 is reserved so (0, 0) packs to long.MinValue rather than the invalid 0 sentinel.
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

/// <summary>A 2 m boundary parent and the surveyed sill control across one cardinal face.</summary>
public readonly record struct UnifiedOutletFace(
    int LogicalCell, int StepX, int StepZ, Meter? ControlAslMeters, Meter ControlDistanceMeters)
{
    /// <summary>Undirected free-drain outlet face for closed-box or synthetic hydraulic tests.</summary>
    public static UnifiedOutletFace FreeDrain(int logicalCell) => new(logicalCell, 0, 0, null, Meter.Zero);

    /// <summary>Adjacent parent in the logical rectangle, or -1 outside it or for a distributed drain.</summary>
    public int ReceiverCell(int width, int height)
    {
        if (StepX == 0 && StepZ == 0) return -1;
        int x = LogicalCell % width + StepX, z = LogicalCell / width + StepZ;
        return (uint)x < (uint)width && (uint)z < (uint)height ? z * width + x : -1;
    }
}

/// <summary>Spatial bounds and cell spacing of a sub-basin's logical 2 m grid.</summary>
public readonly record struct UnifiedSubBasinGridBounds(
    Meter OriginXMeters,
    Meter OriginZMeters,
    int GridWidth,
    int GridHeight,
    Meter CellSizeMeters);

/// <summary>Canonical L3 (54 m) tile footprint and pour-point metadata for a surveyed sub-basin.</summary>
public readonly record struct UnifiedSubBasinL3Extent(
    long MinL3Ix,
    long MaxL3Ix,
    long MinL3Iz,
    long MaxL3Iz,
    long OriginL3Ix,
    long OriginL3Iz,
    long PourPointL3Ix,
    long PourPointL3Iz,
    (long Ix, long Iz)[]? InteriorL3Cells);

/// <summary>
/// One connected solve on the 2 m grid. The outlet faces describe its
/// open boundary. Hydraulic experiments may also use a closed domain.
/// </summary>
public sealed class UnifiedSubBasinDescriptor
{
    private IReadOnlyList<int> _outflowCells;

    public UnifiedSubBasinId Id { get; }
    public Meter OriginXMeters { get; }
    public Meter OriginZMeters { get; }
    public int GridWidth { get; }
    public int GridHeight { get; }
    public Meter CellSizeMeters { get; }
    public AreaM2 DrainageAreaM2 { get; }
    public DischargeM3PerSec TotalBankfullRunoffM3PerSec { get; }
    public long InBasinCellCount { get; }
    public long TotalGridCellCount => (long)GridWidth * GridHeight;
    public int PourPointCellX { get; }
    public int PourPointCellZ { get; }
    public Meter MinElevAslMeters { get; }
    public Meter MaxElevAslMeters { get; }
    public Meter PourPointElevAslMeters { get; }
    public IReadOnlyList<UnifiedOutletFace> OutletFaces { get; private set; }
    public IReadOnlyList<int> OutflowCells => _outflowCells;

    private UnifiedOutletFace SingleOutlet => OutletFaces.Count switch
    {
        0 => default,
        1 => OutletFaces[0],
        _ => throw new InvalidOperationException("Read each exterior sill control from OutletFaces.")
    };

    /// <summary>
    /// Surveyed exterior sill elevation ASL across the single outlet face, or null for an undirected drain.
    /// Multi-outlet basins must enumerate <see cref="OutletFaces"/> instead.
    /// </summary>
    /// <exception cref="InvalidOperationException">Thrown when <see cref="OutletFaces"/> contains more than one outlet face.</exception>
    public Meter? OutletSillAslMeters => SingleOutlet.ControlAslMeters;
    /// <summary>
    /// Distance to the exterior sill control across the single outlet face. Multi-outlet basins must enumerate <see cref="OutletFaces"/>.
    /// </summary>
    /// <exception cref="InvalidOperationException">Thrown when <see cref="OutletFaces"/> contains more than one outlet face.</exception>
    public Meter OutletControlDistanceMeters => SingleOutlet.ControlDistanceMeters;
    /// <summary>
    /// Outward X step of the single outlet face. Multi-outlet basins must enumerate <see cref="OutletFaces"/>.
    /// </summary>
    /// <exception cref="InvalidOperationException">Thrown when <see cref="OutletFaces"/> contains more than one outlet face.</exception>
    public int OutletStepX => SingleOutlet.StepX;
    /// <summary>
    /// Outward Z step of the single outlet face. Multi-outlet basins must enumerate <see cref="OutletFaces"/>.
    /// </summary>
    /// <exception cref="InvalidOperationException">Thrown when <see cref="OutletFaces"/> contains more than one outlet face.</exception>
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
    public (long X, long Z)? PublicationSector { get; private set; }

    public UnifiedSubBasinDescriptor ForPublicationIn(long sectorX, long sectorZ)
    {
        ValidatePublicationSector(Id, PourPointL3Ix, PourPointL3Iz, sectorX, sectorZ);
        if (PublicationSector == (sectorX, sectorZ)) return this;
        var copy = (UnifiedSubBasinDescriptor)MemberwiseClone();
        copy.PublicationSector = (sectorX, sectorZ);
        return copy;
    }

    private static void ValidatePublicationSector(
        UnifiedSubBasinId id, long pourPointL3Ix, long pourPointL3Iz, long sectorX, long sectorZ)
    {
        if (WorldGrid.ParentCoord(pourPointL3Ix, WorldGrid.LevelsL7ToL3) != sectorX
            || WorldGrid.ParentCoord(pourPointL3Iz, WorldGrid.LevelsL7ToL3) != sectorZ
            || id != UnifiedSubBasinId.FromPourPoint(pourPointL3Ix, pourPointL3Iz))
            throw new ArgumentException("An outlet can only publish in its own L7 core.");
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
        var updated = remaining.ToArray();
        copy.OutletFaces = Array.AsReadOnly(updated);
        copy._outflowCells = BuildOutflowCellList(updated);
        return copy;
    }

    public UnifiedSubBasinDescriptor(
        UnifiedSubBasinId id,
        UnifiedSubBasinGridBounds grid,
        AreaM2 drainageAreaM2,
        long inBasinCellCount,
        int pourPointCellX,
        int pourPointCellZ,
        Meter minElevAslMeters,
        Meter maxElevAslMeters,
        Meter pourPointElevAslMeters,
        IReadOnlyList<UnifiedOutletFace> outletFaces,
        UnifiedSubBasinL3Extent l3Extent = default,
        DischargeM3PerSec totalBankfullRunoffM3PerSec = default,
        (long X, long Z)? publicationSector = null)
    {
        if (grid.GridWidth <= 0)
            throw new ArgumentOutOfRangeException(nameof(grid), "Grid width must be positive.");
        if (grid.GridHeight <= 0)
            throw new ArgumentOutOfRangeException(nameof(grid), "Grid height must be positive.");
        if (grid.CellSizeMeters <= Meter.Zero)
            throw new ArgumentOutOfRangeException(nameof(grid), "Cell size must be positive.");
        if (inBasinCellCount < 0)
            throw new ArgumentOutOfRangeException(nameof(inBasinCellCount), "In-basin cell count must be non-negative.");
        if (outletFaces is null)
            throw new ArgumentNullException(nameof(outletFaces));

        if (publicationSector is (long sx, long sz))
            ValidatePublicationSector(id, l3Extent.PourPointL3Ix, l3Extent.PourPointL3Iz, sx, sz);

        Id = id;
        OriginXMeters = grid.OriginXMeters;
        OriginZMeters = grid.OriginZMeters;
        GridWidth = grid.GridWidth;
        GridHeight = grid.GridHeight;
        CellSizeMeters = grid.CellSizeMeters;
        DrainageAreaM2 = drainageAreaM2;
        TotalBankfullRunoffM3PerSec = totalBankfullRunoffM3PerSec;
        InBasinCellCount = inBasinCellCount;
        PourPointCellX = pourPointCellX;
        PourPointCellZ = pourPointCellZ;
        MinElevAslMeters = minElevAslMeters;
        MaxElevAslMeters = maxElevAslMeters;
        PourPointElevAslMeters = pourPointElevAslMeters;
        PublicationSector = publicationSector;

        long totalCells = (long)grid.GridWidth * grid.GridHeight;
        var faces = new UnifiedOutletFace[outletFaces.Count];
        for (int i = 0; i < faces.Length; i++)
            faces[i] = outletFaces[i];
        Array.Sort(faces, static (a, b) => a.LogicalCell.CompareTo(b.LogicalCell));
        for (int i = 0; i < faces.Length; i++)
        {
            var face = faces[i];
            if ((uint)face.LogicalCell >= totalCells || (i > 0 && faces[i - 1].LogicalCell == face.LogicalCell))
                throw new ArgumentException("Each outlet requires its own valid parent.", nameof(outletFaces));
            bool directed = face.StepX != 0 || face.StepZ != 0;
            if (directed && Math.Abs((long)face.StepX) + Math.Abs((long)face.StepZ) != 1)
                throw new ArgumentException("An outlet face must be cardinal.", nameof(outletFaces));
            if (face.ControlAslMeters is Meter height
                ? !height.IsFinite() || !face.ControlDistanceMeters.IsFinite() || face.ControlDistanceMeters <= Meter.Zero
                : face.ControlDistanceMeters != Meter.Zero)
                throw new ArgumentException("Invalid exterior sill height or distance.", nameof(outletFaces));
            if (faces.Length > 1 && (!directed || !face.ControlAslMeters.HasValue))
                throw new ArgumentException("Every surveyed face needs a direction, height, and distance.", nameof(outletFaces));
        }

        OutletFaces = Array.AsReadOnly(faces);
        _outflowCells = BuildOutflowCellList(faces);
        MinL3Ix = l3Extent.MinL3Ix;
        MaxL3Ix = l3Extent.MaxL3Ix;
        MinL3Iz = l3Extent.MinL3Iz;
        MaxL3Iz = l3Extent.MaxL3Iz;
        OriginL3Ix = l3Extent.OriginL3Ix;
        OriginL3Iz = l3Extent.OriginL3Iz;
        PourPointL3Ix = l3Extent.PourPointL3Ix;
        PourPointL3Iz = l3Extent.PourPointL3Iz;
        InteriorL3Cells = l3Extent.InteriorL3Cells ?? Array.Empty<(long, long)>();
    }

    private static IReadOnlyList<int> BuildOutflowCellList(UnifiedOutletFace[] faces)
    {
        if (faces.Length == 0) return Array.Empty<int>();
        var indices = new int[faces.Length];
        for (int i = 0; i < faces.Length; i++)
            indices[i] = faces[i].LogicalCell;
        return Array.AsReadOnly(indices);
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
    public Fraction NormalXFrac { get; }
    public Fraction NormalYFrac { get; }
    public Fraction NormalZFrac { get; }
    public Fraction CanopyShadeFrac { get; }
    public Fraction CanopySnowPassFrac { get; }
    public LeafAreaIndex TreeLai { get; }
    public Meter RootDepthMeters { get; }
    public bool InBasin { get; }

    public UnifiedCell2mStatic(
        Meter elevAslMeters,
        Meter regolithDepthMeters,
        Fraction normalXFrac,
        Fraction normalYFrac,
        Fraction normalZFrac,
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
        NormalXFrac = normalXFrac;
        NormalYFrac = normalYFrac;
        NormalZFrac = normalZFrac;
        CanopyShadeFrac = canopyShadeFrac.Limit01();
        CanopySnowPassFrac = canopySnowPassFrac.Limit01();
        TreeLai = LeafAreaIndex.Max(LeafAreaIndex.Zero, treeLai);
        RootDepthMeters = Meter.Max(Meter.Zero, rootDepthMeters);
        InBasin = inBasin;
    }
}

/// <summary>
/// Canonical dynamic two-layer water &amp; snowpack state for one 2 m cell (1:1 parity with the GPU dynamic hydrology layout).
/// </summary>
public readonly struct UnifiedCell2mDynamic
{
    public Meter SnowWaterEquivalentMeters { get; }
    public Meter SoilWaterMeters { get; }
    public Meter SurfaceDepthMeters { get; }
    public Meter CumInfilMeters { get; }
    public UnitDischargeM2PerSec QxM2PerSec { get; }
    public UnitDischargeM2PerSec QzM2PerSec { get; }
    public Meter CanopyStoreMeters { get; }
    public Meter LossAccumMeters { get; }
    public Meter IceThicknessMeters { get; }

    public UnifiedCell2mDynamic(
        Meter snowWaterEquivalentMeters,
        Meter soilWaterMeters,
        Meter surfaceDepthMeters,
        Meter cumInfilMeters,
        UnitDischargeM2PerSec qxM2PerSec,
        UnitDischargeM2PerSec qzM2PerSec,
        Meter canopyStoreMeters,
        Meter lossAccumMeters,
        Meter iceThicknessMeters = default)
    {
        // Meter comparisons round to a micrometer. Preserve smaller positive
        // films and loss terms across GPU readback and initial-state upload.
        static Meter Nonnegative(Meter value) =>
            value.Meters() < Fraction.Zero ? Meter.Zero : value;
        SnowWaterEquivalentMeters = Nonnegative(snowWaterEquivalentMeters);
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
/// Populated static 2 m grid for a single sub-basin, ready for direct upload to GPU memory or C# reference solving.
/// </summary>
public sealed class UnifiedBasinStaticGrid
{
    public UnifiedSubBasinDescriptor Descriptor { get; }
    private const int PageSide = WorldGrid.L0PerL3Axis;
    private const int PageSize = PageSide * PageSide;
    private readonly UnifiedCell2mStatic[]? _dense;
    private readonly Func<int, UnifiedCell2mStatic>? _sample;
    private readonly int _logicalCellCount;

    public UnifiedCell2mStatic[] Cells => _dense ?? throw new InvalidOperationException(
        "A watershed uses survey pages. Access the packed field through GetCell.");

    /// <summary>
    /// Sparse L3 page directory sized to ceil(GridWidth / 27) x ceil(GridHeight / 27) so padding-column
    /// lookups in <see cref="Pack"/> read 0 (-1) safely; valid interior pages fit within floor(W/27) x floor(H/27).
    /// </summary>
    public int[] Directory { get; } = Array.Empty<int>();
    public int Count => _dense?.Length ?? checked(Descriptor.InteriorL3Cells.Length * PageSize);

    public UnifiedCell2mStatic GetCell(int packedIndex)
        => _dense != null ? _dense[packedIndex] : _sample!(packedIndex);

    [MethodImpl(MethodImplOptions.AggressiveInlining)]
    public int Pack(int logical)
    {
        if ((uint)logical >= (uint)_logicalCellCount) return -1;
        if (_dense != null) return _dense[logical].InBasin ? logical : -1;
        int x = logical % GridWidth, z = logical / GridWidth;
        int pitch = (GridWidth + PageSide - 1) / PageSide;
        int start = Directory[(z / PageSide) * pitch + x / PageSide];
        return start == 0 ? -1 : start - 1 + (z % PageSide) * PageSide + x % PageSide;
    }

    [MethodImpl(MethodImplOptions.AggressiveInlining)]
    public int Logical(int packedIndex)
    {
        if ((uint)packedIndex >= (uint)Count) return -1;
        if (_dense != null) return packedIndex;
        var (ix, iz) = Descriptor.InteriorL3Cells[packedIndex / PageSize];
        int x = (int)(ix - Descriptor.OriginL3Ix) * PageSide + packedIndex % PageSide;
        int z = (int)(iz - Descriptor.OriginL3Iz) * PageSide + packedIndex / PageSide % PageSide;
        return z * GridWidth + x;
    }

    internal UnifiedBasinStaticGrid(
        UnifiedSubBasinDescriptor descriptor,
        RefinedBed columns,
        Func<UnifiedBasinStaticGrid, int, UnifiedCell2mStatic> sample)
    {
        Descriptor = descriptor ?? throw new ArgumentNullException(nameof(descriptor));
        Columns = columns ?? throw new ArgumentNullException(nameof(columns));
        if (sample is null) throw new ArgumentNullException(nameof(sample));

        _logicalCellCount = checked(descriptor.GridWidth * descriptor.GridHeight);
        _sample = i => sample(this, i);
        int pitch = (GridWidth + PageSide - 1) / PageSide;
        int rows = (GridHeight + PageSide - 1) / PageSide;
        Directory = new int[checked(pitch * rows)];
        if (Count == 0 || Count != descriptor.InBasinCellCount)
            throw new ArgumentException("Watershed area and routing page count disagree.", nameof(descriptor));

        int fullPageCols = GridWidth / PageSide;
        int fullPageRows = GridHeight / PageSide;
        for (int i = 0; i < descriptor.InteriorL3Cells.Length; ++i)
        {
            var (ix, iz) = descriptor.InteriorL3Cells[i];
            int x = checked((int)(ix - descriptor.OriginL3Ix));
            int z = checked((int)(iz - descriptor.OriginL3Iz));
            if ((uint)x >= (uint)fullPageCols || (uint)z >= (uint)fullPageRows || Directory[z * pitch + x] != 0)
                throw new ArgumentException("Invalid or duplicated routing page.", nameof(descriptor));
            Directory[z * pitch + x] = checked(i * PageSize + 1);
        }
        Descriptor = descriptor.ResolveBoundary(index => Pack(index) >= 0);
    }

    public RefinedBed Columns { get; }
    public IReadOnlyList<GeologyBuriedBoulder> SurfaceBlocks { get; internal set; } = Array.Empty<GeologyBuriedBoulder>();

    public int GridWidth => Descriptor.GridWidth;
    public int GridHeight => Descriptor.GridHeight;

    public UnifiedBasinStaticGrid(
        UnifiedSubBasinDescriptor descriptor,
        UnifiedCell2mStatic[] cells,
        RefinedBed? columns = null)
    {
        Descriptor = descriptor ?? throw new ArgumentNullException(nameof(descriptor));
        _dense = cells ?? throw new ArgumentNullException(nameof(cells));
        Columns = columns ?? RefinedBed.Empty;
        _logicalCellCount = checked(descriptor.GridWidth * descriptor.GridHeight);

        if (cells.Length != _logicalCellCount)
            throw new ArgumentException("Static cell array length must match GridWidth * GridHeight.", nameof(cells));

        Descriptor = descriptor.ResolveBoundary(index => (uint)index < (uint)cells.Length && cells[index].InBasin);
    }
}

/// <summary>
/// Authoritative 2 m unified full-watershed hydrology source implemented by
/// <c>MikeSurvival.GpuCompute.GpuWatershedCompute</c> (published resident basins).
/// Attached to <see cref="TerrainField"/> via <see cref="TerrainField.AttachUnified2mHydrology"/>.
/// </summary>
public interface IUnified2mHydrologySource : ILiveWaterView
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

    /// <summary>Accept the whole footprint on one completed time slice or leave all columns unchanged.</summary>
    bool TryApplyInputs(ReadOnlySpan<WaterColumnInput> inputs);
}

/// <summary>
/// Meteorological forcing subset for a single vertical step of the unified 2 m watershed solver,
/// mapped into <c>VertParamsBuf</c> in <c>src/MikeSurvival.GpuCompute/Shaders/watershed_2m_vertical.glsl</c>.
/// </summary>
public readonly struct UnifiedWatershedForcing
{
    private static readonly Fraction MmPerHourToMpsDivisor = Fraction.Of(3_600_000.0);

    public SpeedMps PrecipRateMps { get; }
    public TempC TempRefC { get; }
    public Meter RefElevAslMeters { get; }
    public IrradianceWPerM2 SolarIrradianceWPerM2 { get; }
    public Fraction SunDirX { get; }
    public Fraction SunDirY { get; }
    public Fraction SunDirZ { get; }
    public SpeedMps WindSpeedMps { get; }
    public PressureKpa VpdKpa { get; }

    public UnifiedWatershedForcing(
        SpeedMps precipRateMps,
        TempC tempRefC,
        Meter refElevAslMeters,
        IrradianceWPerM2 solarIrradianceWPerM2,
        Fraction sunDirX,
        Fraction sunDirY,
        Fraction sunDirZ,
        SpeedMps windSpeedMps,
        PressureKpa vpdKpa)
    {
        PrecipRateMps = precipRateMps;
        TempRefC = tempRefC;
        RefElevAslMeters = refElevAslMeters;
        SolarIrradianceWPerM2 = solarIrradianceWPerM2;
        SunDirX = sunDirX;
        SunDirY = sunDirY;
        SunDirZ = sunDirZ;
        WindSpeedMps = windSpeedMps;
        VpdKpa = vpdKpa;
    }

    /// <summary>
    /// Stateless, observer-invariant forcing extraction from <see cref="RockiesWeatherModel"/> at any
    /// signed world timestamp (including negative pre-Day-0 water-year timestamps).
    /// </summary>
    public static UnifiedWatershedForcing FromRockiesWeather(
        RockiesWeatherModel weather,
        Meter sampleXMeters,
        Meter sampleZMeters,
        Meter refElevAslMeters,
        WorldTimeSeconds worldTime,
        RockiesWeatherOverride? weatherOverride,
        out Fraction relHumidityFrac,
        out IrradianceWPerM2 diffuseHorizontalWPerM2)
    {
        if (weather is null)
            throw new ArgumentNullException(nameof(weather));

        RockiesWeatherSample sample = weather.SampleAt(
            sampleXMeters, sampleZMeters, refElevAslMeters, worldTime,
            out RockiesWeatherModel.ShortwaveRadiation shortwave, weatherOverride);
        SpeedMps precipMps = SpeedMps.Mps(sample.PrecipRateMmPerHour.MmPerHour() / MmPerHourToMpsDivisor);
        diffuseHorizontalWPerM2 = shortwave.DiffuseHorizontalWPerM2;
        PressureKpa esKpa = RockiesWeatherModel.ComputeSaturationVaporPressureWaterKpa(sample.AirTempC);
        relHumidityFrac = sample.RelativeHumidityFrac.Limit01();
        PressureKpa vpdKpa = PressureKpa.Kpa(esKpa.Kpa() * (Fraction.One - relHumidityFrac).Limit01());

        return new UnifiedWatershedForcing(
            precipRateMps: precipMps,
            tempRefC: sample.AirTempC,
            refElevAslMeters: refElevAslMeters,
            solarIrradianceWPerM2: shortwave.DirectNormalWPerM2,
            sunDirX: shortwave.SunDirX,
            sunDirY: shortwave.SunDirY,
            sunDirZ: shortwave.SunDirZ,
            windSpeedMps: sample.WindSpeedMps,
            vpdKpa: vpdKpa);
    }
}

/// <summary>
/// Single source of truth for physical constants shared with Vulkan GLSL <c>watershed_2m_*.glsl</c> compute kernels.
/// Anchored to published Colorado Front Range / Gordon Gulch CZO science (Rawls et al. 1983,
/// Hock 1999, Hood et al. 1999, Jarrett 1984).
/// </summary>
public static class UnifiedWatershedConstants
{
    private static readonly Fraction MmPerDayToMpsDivisor = Fraction.Of(86_400_000.0);

    // Spatial discretization (rooted in centered 3x3 WorldGrid: L0 = 2 m, L3 = 54 m = 27x27 L0)
    public static readonly Meter CellSizeMeters = WorldGrid.L0Meters;
    public static readonly AreaM2 CellAreaM2 = WorldGrid.L0AreaM2;
    public static readonly AreaM2 MacroCellAreaM2 = WorldGrid.L3Meters * WorldGrid.L3Meters;
    public const int L0PerL3Axis = WorldGrid.L0PerL3Axis;
    public const int TileSize = 16; // 16 x 16 = 256 2 m cells (32 x 32 m) per GPU active tile

    // Canonical time stepping
    public static readonly WorldSeconds CanonicalVerticalDtSeconds = WorldSeconds.Seconds(60.0);
    public const int CanonicalSurfaceFlowSubstepsPerMinute = 960;

    // Sandy-loam Colorado Front Range regolith (Rawls et al. 1983: theta_e = 0.412, theta_fc = 0.207, theta_wp = 0.095)
    public static readonly Fraction ThetaEFrac = Fraction.Of(0.412);
    public static readonly Fraction ThetaFcFrac = Fraction.Of(0.207);
    public static readonly Fraction ThetaWpFrac = Fraction.Of(0.095);
    public static readonly Fraction SFcFrac = Fraction.Of(0.207 / 0.412); // 0.502427184466...
    public static readonly Fraction SWpFrac = Fraction.Of(0.095 / 0.412); // 0.230582524272...
    public static readonly SpeedMps KsMps = SpeedMps.Mps(Fraction.Of(0.0109 / 3600.0)); // 10.9 mm/h
    public static readonly Meter PsiFMeters = Meter.Create(0.1101); // Green-Ampt wetting-front suction head (m)
    public static readonly SpeedMps DarcyLateralKMps = SpeedMps.Mps(Fraction.Of(1.0 / 3600.0)); // [D] Uniform effective lateral conductivity, 1 m/h (design/groundwater.md)

    // Surface hydraulics (Jarrett 1984 Rocky Mountain mountain streams & vegetated slopes)
    public static readonly ManningRoughness ManningN = ManningRoughness.Of(Fraction.Of(0.045));
    public static readonly AccelerationMps2 GravityMps2 = AccelerationMps2.StandardGravity;
    public static readonly Meter SurfaceWetThresholdMeters = Meter.Create(1.0e-4);

    // Atmospheric lapse & snowpack energy balance (Hock 1999 melt; Hood et al. 1999 Niwot Ridge sublimation)
    public static readonly TempLapseCPerMeter LapseCPerMeter = TempLapseCPerMeter.CPerMeter(0.0065);
    public static readonly DensityKgPerM3 SnowDensityKgPerM3 = DensityKgPerM3.KgPerM3(Fraction.Of(310.0));
    public static readonly DensityKgPerM3 WaterDensityKgPerM3 = DensityKgPerM3.KgPerM3(Fraction.Of(1000.0));
    public static readonly Fraction HockMeltFactor = Fraction.Of(4.5);              // mm / day / degC
    public static readonly Fraction HockRadiationMeltFactor = Fraction.Of(0.008);   // mm / day / degC / (W/m^2)
    public static readonly SnowMeltTempFactorMpsPerC HockTempFactorMpsPerC =
        SnowMeltTempFactorMpsPerC.FromMmPerDayPerC(HockMeltFactor);
    public static readonly SnowMeltRadFactorMpsPerCWm2 HockRadFactorMpsPerCWm2 =
        SnowMeltRadFactorMpsPerCWm2.FromMmPerDayPerCWm2(HockRadiationMeltFactor);
    public static readonly Fraction HoodSublimCoeff = Fraction.Of(0.95);            // mm / day / kPa
    public static readonly SublimationRateCoeffMpsPerKpa HoodSublimRateCoeff =
        SublimationRateCoeffMpsPerKpa.FromMmPerDayPerKpa(HoodSublimCoeff);
    public static readonly Fraction HoodSublimWindCoeff = Fraction.Of(0.45);        // (m/s)^-1
    public static readonly Fraction HoodSublimMaxMmPerDay = Fraction.Of(2.2);       // mm / day cap
    public static readonly SpeedMps HoodSublimMaxRateMps =
        SpeedMps.Mps(HoodSublimMaxMmPerDay / MmPerDayToMpsDivisor);

    // Canopy interception & evapotranspiration
    public static readonly Meter CanopyStoragePerLaiMeters = Meter.Create(0.0002); // 0.20 mm / LAI
    public static readonly Fraction PriestleyTaylorAlpha = Fraction.Of(1.26);
}
