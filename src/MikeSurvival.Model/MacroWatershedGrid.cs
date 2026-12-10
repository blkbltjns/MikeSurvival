using System;
using System.Collections.Concurrent;
using System.Collections.Generic;
using System.Diagnostics;
using System.Threading;

namespace MikeSurvival.Model;

/// <summary>Lazy streaming state for a centered 1,024 m x 1,024 m macro-cell.</summary>
public enum MacroCellState : byte
{
    Undiscovered = 0,
    TopographyOnly = 1,
    HydrologyCarved = 2,
}

/// <summary>Optional inclusive macro-cell bounds for bounded test or scenario domains.</summary>
public readonly struct MacroGridBounds
{
    public int MinCellX { get; }
    public int MinCellZ { get; }
    public int MaxCellX { get; }
    public int MaxCellZ { get; }

    public int CellsX => MaxCellX - MinCellX + 1;
    public int CellsZ => MaxCellZ - MinCellZ + 1;
    public int TotalCells => CellsX * CellsZ;

    public MacroGridBounds(int minCellX, int minCellZ, int maxCellX, int maxCellZ)
    {
        if (maxCellX < minCellX)
            throw new ArgumentOutOfRangeException(nameof(maxCellX), "MaxCellX must be >= MinCellX.");
        if (maxCellZ < minCellZ)
            throw new ArgumentOutOfRangeException(nameof(maxCellZ), "MaxCellZ must be >= MinCellZ.");

        MinCellX = minCellX;
        MinCellZ = minCellZ;
        MaxCellX = maxCellX;
        MaxCellZ = maxCellZ;
    }

    public bool ContainsCell(int cellX, int cellZ)
        => cellX >= MinCellX && cellX <= MaxCellX && cellZ >= MinCellZ && cellZ <= MaxCellZ;
}

/// <summary>Telemetry for <see cref="MacroWatershedGrid"/> discovery and reuse.</summary>
public readonly struct MacroWatershedStats
{
    public int LoadedMacroCells { get; }
    public int TopographyOnlyCells { get; }
    public int HydrologyCarvedCells { get; }
    public int LastDiscoveryNewlyTopographyCells { get; }
    public int LastDiscoveryNewlyCarvedCells { get; }
    public int LastDiscoveryNewlyCarvedSubCells { get; }
    public int LastDiscoveryReusedCarvedSubCells { get; }
    public DischargeM3PerSec LastTargetMaxDischarge { get; }
    public float LastDiscoveryMs { get; }
    public float GeologicCarveYearsApplied { get; }

    public MacroWatershedStats(
        int loadedMacroCells,
        int topographyOnlyCells,
        int hydrologyCarvedCells,
        int lastDiscoveryNewlyTopographyCells,
        int lastDiscoveryNewlyCarvedCells,
        int lastDiscoveryNewlyCarvedSubCells,
        int lastDiscoveryReusedCarvedSubCells,
        DischargeM3PerSec lastTargetMaxDischarge,
        float lastDiscoveryMs,
        float geologicCarveYearsApplied = 0f)
    {
        LoadedMacroCells = loadedMacroCells;
        TopographyOnlyCells = topographyOnlyCells;
        HydrologyCarvedCells = hydrologyCarvedCells;
        LastDiscoveryNewlyTopographyCells = lastDiscoveryNewlyTopographyCells;
        LastDiscoveryNewlyCarvedCells = lastDiscoveryNewlyCarvedCells;
        LastDiscoveryNewlyCarvedSubCells = lastDiscoveryNewlyCarvedSubCells;
        LastDiscoveryReusedCarvedSubCells = lastDiscoveryReusedCarvedSubCells;
        LastTargetMaxDischarge = lastTargetMaxDischarge;
        LastDiscoveryMs = lastDiscoveryMs;
        GeologicCarveYearsApplied = geologicCarveYearsApplied;
    }
}

/// <summary>Full-box reference Priority-Flood + D8 hydrology solution for exact verification.</summary>
public sealed class MacroGroundTruthResult
{
    private readonly Meter[] _rawBedElevMeters;
    private readonly Meter[] _filledSurfaceElevMeters;
    private readonly Meter[] _lakeSurfaceElevMeters;
    private readonly Meter[] _lakeDepthMeters;
    private readonly DischargeM3PerSec[] _dischargeM3PerSec;
    private readonly Meter[] _carvedBedDeltaMeters;
    private readonly int[] _downstreamSubIdx;

    public MacroGridBounds Bounds { get; }
    public int WorldSubCellsX { get; }
    public int WorldSubCellsZ { get; }

    internal MacroGroundTruthResult(
        MacroGridBounds bounds,
        int worldSubCellsX,
        int worldSubCellsZ,
        Meter[] rawBedElevMeters,
        Meter[] filledSurfaceElevMeters,
        Meter[] lakeSurfaceElevMeters,
        Meter[] lakeDepthMeters,
        DischargeM3PerSec[] dischargeM3PerSec,
        Meter[] carvedBedDeltaMeters,
        int[] downstreamSubIdx)
    {
        Bounds = bounds;
        WorldSubCellsX = worldSubCellsX;
        WorldSubCellsZ = worldSubCellsZ;
        _rawBedElevMeters = rawBedElevMeters;
        _filledSurfaceElevMeters = filledSurfaceElevMeters;
        _lakeSurfaceElevMeters = lakeSurfaceElevMeters;
        _lakeDepthMeters = lakeDepthMeters;
        _dischargeM3PerSec = dischargeM3PerSec;
        _carvedBedDeltaMeters = carvedBedDeltaMeters;
        _downstreamSubIdx = downstreamSubIdx;
    }

    public DischargeM3PerSec GetMacroCellMaxDischarge(int cellX, int cellZ)
    {
        if (!Bounds.ContainsCell(cellX, cellZ))
            throw new ArgumentOutOfRangeException(nameof(cellX));

        int sub0X = (cellX - Bounds.MinCellX) * MacroWatershedGrid.SubCellsPerMacroAxis;
        int sub0Z = (cellZ - Bounds.MinCellZ) * MacroWatershedGrid.SubCellsPerMacroAxis;
        DischargeM3PerSec maxQ = DischargeM3PerSec.Zero;
        for (int lz = 0; lz < MacroWatershedGrid.SubCellsPerMacroAxis; lz++)
        {
            int row = (sub0Z + lz) * WorldSubCellsX + sub0X;
            for (int lx = 0; lx < MacroWatershedGrid.SubCellsPerMacroAxis; lx++)
            {
                DischargeM3PerSec q = _dischargeM3PerSec[row + lx];
                if (q > maxQ)
                    maxQ = q;
            }
        }
        return maxQ;
    }

    public DischargeM3PerSec GetSubCellDischarge(int worldSubX, int worldSubZ)
        => _dischargeM3PerSec[ToLocalIndex(worldSubX, worldSubZ)];

    public Meter GetSubCellCarvedBedDeltaMeters(int worldSubX, int worldSubZ)
        => _carvedBedDeltaMeters[ToLocalIndex(worldSubX, worldSubZ)];

    public Meter GetSubCellLakeDepthMeters(int worldSubX, int worldSubZ)
        => _lakeDepthMeters[ToLocalIndex(worldSubX, worldSubZ)];

    public Meter GetSubCellRawBedElevMeters(int worldSubX, int worldSubZ)
        => _rawBedElevMeters[ToLocalIndex(worldSubX, worldSubZ)];

    public Meter GetSubCellFilledSurfaceElevMeters(int worldSubX, int worldSubZ)
        => _filledSurfaceElevMeters[ToLocalIndex(worldSubX, worldSubZ)];

    public Meter GetSubCellLakeSurfaceElevMeters(int worldSubX, int worldSubZ)
        => _lakeSurfaceElevMeters[ToLocalIndex(worldSubX, worldSubZ)];

    public int GetSubCellDownstreamIndex(int worldSubX, int worldSubZ)
        => _downstreamSubIdx[ToLocalIndex(worldSubX, worldSubZ)];

    internal Fraction GetDischargeFracAt(int worldSubX, int worldSubZ)
        => _dischargeM3PerSec[ToLocalIndex(worldSubX, worldSubZ)].CubicMetersPerSec();

    private int ToLocalIndex(int worldSubX, int worldSubZ)
    {
        int lx = worldSubX - MacroWatershedGrid.MacroToSub0(Bounds.MinCellX);
        int lz = worldSubZ - MacroWatershedGrid.MacroToSub0(Bounds.MinCellZ);
        if ((uint)lx >= (uint)WorldSubCellsX || (uint)lz >= (uint)WorldSubCellsZ)
            throw new ArgumentOutOfRangeException(nameof(worldSubX));
        return lz * WorldSubCellsX + lx;
    }
}

/// <summary>
/// Infinite-world lazy Uphill Edge-Connected Sub-Basin Discovery macro watershed engine
/// (1,024 m x 1,024 m centered macro-cells on [-512, +512) at 16 x 16 = 64 m sub-cells over
/// arbitrary signed (CellX, CellZ)). Discovers exact upstream sub-basins on demand across
/// macro-cell boundaries using Priority-Flood depression filling (Barnes 2014) and reverse-D8
/// tracing with interior sub-basin pruning and canonical global (worldSubZ, worldSubX) tie-breaking.
/// </summary>
public sealed class MacroWatershedGrid
{
    public const int SubCellsPerMacroAxis = WatershedHistoryConstants.SubCellsPerMacroAxis; // 16
    public const int CenteredSubOffset = WatershedHistoryConstants.CenteredSubOffset; // 8 -> sub0 = cell * 16 - 8
    private const int SubCellsPerMacroCell = SubCellsPerMacroAxis * SubCellsPerMacroAxis; // 256
    private const double MacroCellSizeD = 1024.0;
    private const double SubCellSizeD = MacroCellSizeD / SubCellsPerMacroAxis; // 64.0 m
    private const double SubCellAreaM2 = SubCellSizeD * SubCellSizeD; // 4096.0 m^2
    private const double PriorityFloodEpsilonMeters = 1e-4;
    private const double LakeProbeMaxDepthMeters = 85.0;
    private const int LakeProbeMaxUnfloodedSteps = 32;
    private const int LakeProbeMaxSteps = 128;
    private const double BaseRunoffRateMps = 0.085e-6;
    private const double BaseStreamPowerKPerYear = 2.4e-5;
    private const double BaseHillslopeKappaM2PerYr = 0.022;
    private const double MaxCarvedIncisionMeters = 45.0;
    private const int MaxLoadedCellsSafetyCap = 4096;

    public static readonly Meter MacroCellSizeMeters = WatershedHistoryConstants.MacroCellSizeMeters;
    public static readonly Meter SubCellSizeMeters = WatershedHistoryConstants.SubCellSizeMeters;

    private static readonly int[] Dx8 = { 1, 1, 0, -1, -1, -1, 0, 1 };
    private static readonly int[] Dz8 = { 0, 1, 1, 1, 0, -1, -1, -1 };
    private static readonly double[] Dist8Meters =
    {
        SubCellSizeD,
        SubCellSizeD * Math.Sqrt(2.0),
        SubCellSizeD,
        SubCellSizeD * Math.Sqrt(2.0),
        SubCellSizeD,
        SubCellSizeD * Math.Sqrt(2.0),
        SubCellSizeD,
        SubCellSizeD * Math.Sqrt(2.0),
    };

    private sealed class MacroCellData
    {
        internal readonly int CellX;
        internal readonly int CellZ;
        internal MacroCellState State;
        internal int CarvedSubCellCount;
        internal bool AllSubCellsCarved => CarvedSubCellCount >= SubCellsPerMacroCell;

        internal readonly bool[] IsCarved = new bool[SubCellsPerMacroCell];
        internal readonly Fraction[] RawBedElevMeters = new Fraction[SubCellsPerMacroCell];
        internal readonly float[] RockStrengthMpa = new float[SubCellsPerMacroCell];
        internal readonly float[] SoilThicknessMeters = new float[SubCellsPerMacroCell];
        internal readonly Fraction[] FractureWeaknessFrac = new Fraction[SubCellsPerMacroCell];
        internal readonly Fraction[] BedrockErodibility = new Fraction[SubCellsPerMacroCell];
        internal readonly Fraction[] LocalRunoffM3PerSec = new Fraction[SubCellsPerMacroCell];
        internal readonly Fraction[] FilledSurfaceElevMeters = new Fraction[SubCellsPerMacroCell];
        internal readonly Fraction[] LakeSurfaceElevMeters = new Fraction[SubCellsPerMacroCell];
        internal readonly Fraction[] LakeDepthMeters = new Fraction[SubCellsPerMacroCell];
        internal readonly Fraction[] DischargeM3PerSec = new Fraction[SubCellsPerMacroCell];
        internal readonly Fraction[] CarvedBedDeltaMeters = new Fraction[SubCellsPerMacroCell];
        internal readonly int[] DownstreamSubX = new int[SubCellsPerMacroCell];
        internal readonly int[] DownstreamSubZ = new int[SubCellsPerMacroCell];
        internal readonly bool[] HasDownstream = new bool[SubCellsPerMacroCell];

        // Per-wave transient topology links (never exposed outside MacroWatershedGrid).
        internal int WaveCellIndex;
        internal readonly MacroCellData?[] WaveNeighbors = new MacroCellData?[9];

        internal MacroCellData(int cellX, int cellZ)
        {
            CellX = cellX;
            CellZ = cellZ;
            State = MacroCellState.TopographyOnly;
        }
    }

    private readonly Func<Meter, Meter, Meter> _sampleRawElevationMeters;
    private readonly RockiesGeologyField? _geology;
    private readonly Func<Meter, Meter, Meter>? _sampleEffectiveAslMeters;
    private readonly ConcurrentDictionary<(int CellX, int CellZ), MacroCellData> _cells = new();
    private readonly List<MacroCellData> _loadedCells = new(128);
    private readonly object _mutationLock = new();

    // Scratch buffers dynamically resized per discovery wave.
    private double[] _workFilledElevMeters = Array.Empty<double>();
    private double[] _workLakeSurfaceElevMeters = Array.Empty<double>();
    private long[] _workCanonicalKey = Array.Empty<long>();
    private int[] _workDownstreamIdx = Array.Empty<int>();
    private bool[] _workVisited = Array.Empty<bool>();
    private bool[] _workContributing = Array.Empty<bool>();
    private int[] _workReverseHead = Array.Empty<int>();
    private int[] _workReverseNext = Array.Empty<int>();
    private int[] _heapIndices = new int[4096];
    private double[] _heapKeys = new double[4096];
    private long[] _heapTies = new long[4096];
    private int _heapCount;
    private readonly Queue<int> _bfsQueue = new(8192);
    private readonly List<int> _newlyContributingSubs = new(16384);
    private MacroWatershedStats _lastStats;

    // Compact Fastscape + hillslope diffusion scratch buffers resized per wave.
    private int[] _workToFsIdx = Array.Empty<int>();
    private int[] _fsWorkIdx = Array.Empty<int>();
    private long[] _fsCanonicalKey = Array.Empty<long>();
    private int[] _fsNeighborIdx = Array.Empty<int>();
    private double[] _fsZRaw = Array.Empty<double>();
    private double[] _fsZCarved = Array.Empty<double>();
    private double[] _fsDiffElev = Array.Empty<double>();
    private double[] _fsFilled = Array.Empty<double>();
    private double[] _fsLocalAreaM2 = Array.Empty<double>();
    private double[] _fsPreCarvedInflowAreaM2 = Array.Empty<double>();
    private double[] _fsAreaM2 = Array.Empty<double>();
    private double[] _fsErodScale = Array.Empty<double>();
    private double[] _fsKappaEff = Array.Empty<double>();
    private bool[] _fsIsFixed = Array.Empty<bool>();
    private bool[] _fsVisited = Array.Empty<bool>();
    private bool[] _fsIsLake = Array.Empty<bool>();
    private int[] _fsPopOrder = Array.Empty<int>();
    private int[] _fsReceiver = Array.Empty<int>();
    private double[] _fsReceiverDist = Array.Empty<double>();

    private float _geologicCarveTotalYears;
    private int _geologicCarveSteps;
    private int _progActiveCount;
    private int _progTotalNodes;
    private int _progTargetCellX;
    private int _progTargetCellZ;
    private int _progNewlyTopoCells;
    private int _progNewlyCarvedCells;
    private int _progReusedCarvedSubCells;
    private Stopwatch? _progStopwatch;

    public MacroGridBounds? Bounds { get; }
    public int? LastTargetCellX { get; private set; }
    public int? LastTargetCellZ { get; private set; }
    public int ProgressiveCarveStepIndex { get; private set; }
    public int ProgressiveCarveTotalSteps => _geologicCarveSteps;
    public bool IsProgressiveCarveActive { get; private set; }
    public int CarveRevision { get; private set; }

    /// <summary>Total simulated geologic carveout duration (years) run on newly discovered sub-basins.</summary>
    public float GeologicCarveTotalYears
    {
        get => _geologicCarveTotalYears;
        set
        {
            if (value < 0f || float.IsNaN(value) || float.IsInfinity(value))
                throw new ArgumentOutOfRangeException(nameof(value), "GeologicCarveTotalYears must be finite and >= 0.");
            _geologicCarveTotalYears = value;
        }
    }

    /// <summary>Number of implicit Braun &amp; Willett (2013) Fastscape steps over <see cref="GeologicCarveTotalYears"/>.</summary>
    public int GeologicCarveSteps
    {
        get => _geologicCarveSteps;
        set
        {
            if (value < 1)
                throw new ArgumentOutOfRangeException(nameof(value), "GeologicCarveSteps must be >= 1.");
            _geologicCarveSteps = value;
        }
    }

    public MacroWatershedGrid(
        Func<Meter, Meter, Meter> sampleRawElevationMeters,
        RockiesGeologyField? geology = null,
        MacroGridBounds? bounds = null,
        Func<Meter, Meter, Meter>? sampleEffectiveAslMeters = null,
        float geologicCarveTotalYears = 10_000f,
        int geologicCarveSteps = 20)
    {
        _sampleRawElevationMeters = sampleRawElevationMeters
            ?? throw new ArgumentNullException(nameof(sampleRawElevationMeters));
        _geology = geology;
        Bounds = bounds;
        _sampleEffectiveAslMeters = sampleEffectiveAslMeters;
        GeologicCarveTotalYears = geologicCarveTotalYears;
        GeologicCarveSteps = geologicCarveSteps;
        _lastStats = ComputeStats(0, 0, 0, 0, DischargeM3PerSec.Zero, 0.0, 0f);
    }

    public void Reset()
    {
        lock (_mutationLock)
        {
            _cells.Clear();
            _loadedCells.Clear();
            LastTargetCellX = null;
            LastTargetCellZ = null;
            IsProgressiveCarveActive = false;
            ProgressiveCarveStepIndex = 0;
            _progActiveCount = 0;
            _progTotalNodes = 0;
            _progStopwatch = null;
            CarveRevision++;
            _lastStats = ComputeStats(0, 0, 0, 0, DischargeM3PerSec.Zero, 0.0, 0f);
        }
    }

    public MacroWatershedStats GetStats()
    {
        lock (_mutationLock)
            return _lastStats;
    }

    public MacroCellState GetCellState(int cellX, int cellZ)
    {
        if (Bounds is { } b && !b.ContainsCell(cellX, cellZ))
            return MacroCellState.Undiscovered;

        return _cells.TryGetValue((cellX, cellZ), out MacroCellData? cell)
            ? cell.State
            : MacroCellState.Undiscovered;
    }

    /// <summary>Returns true only when all 256 sub-cells of (<paramref name="cellX"/>, <paramref name="cellZ"/>) are carved.</summary>
    public bool AreAllSubCellsCarved(int cellX, int cellZ)
    {
        if (Bounds is { } b && !b.ContainsCell(cellX, cellZ))
            return false;

        return _cells.TryGetValue((cellX, cellZ), out MacroCellData? cell) && cell.AllSubCellsCarved;
    }

    /// <summary>First 64 m global sub-cell index along an axis inside centered macro-cell <paramref name="cellCoord"/> (<c>cell * 16 - 8</c>).</summary>
    public static int MacroToSub0(int cellCoord)
        => WatershedHistoryConstants.MacroToSub0(cellCoord);

    /// <summary>Maps a 64 m global sub-cell index to its centered [-512, +512) 1,024 m macro-cell index.</summary>
    public static int SubToMacroCoord(int worldSubCoord)
        => WatershedHistoryConstants.SubToMacroCoord(worldSubCoord);

    /// <summary>Minimum world coordinate (metres) of centered macro-cell <paramref name="cellCoord"/> (<c>cell * 1024 - 512</c>).</summary>
    public static Meter MacroCellOriginMeters(int cellCoord)
        => SubCellSizeMeters * Fraction.Of(MacroToSub0(cellCoord));

    /// <summary>World center coordinate (metres) of centered macro-cell <paramref name="cellCoord"/> (<c>cell * 1024</c>).</summary>
    public static Meter MacroCellCenterMeters(int cellCoord)
        => MacroCellSizeMeters * Fraction.Of(cellCoord);

    /// <summary>Converts a world horizontal coordinate (metres) to signed centered macro-cell coordinates.</summary>
    public static (int CellX, int CellZ) WorldToMacroCell(Meter worldXMeters, Meter worldZMeters)
    {
        int subX = WatershedHistoryConstants.WorldToSubCoord(worldXMeters);
        int subZ = WatershedHistoryConstants.WorldToSubCoord(worldZMeters);
        return (SubToMacroCoord(subX), SubToMacroCoord(subZ));
    }

    /// <summary>
    /// Discovers and carves the upstream watershed feeding the macro-cell containing (worldX, worldZ)
    /// plus any neighbor macro-cell within 32 m so bilinear stencils across macro-cell edges are carved on both sides.
    /// </summary>
    public MacroWatershedStats DiscoverAtWorld(Meter worldXMeters, Meter worldZMeters)
    {
        lock (_mutationLock)
        {
            (int cellX, int cellZ) = WorldToMacroCell(worldXMeters, worldZMeters);
            if (Bounds is { } b && !b.ContainsCell(cellX, cellZ))
                throw new ArgumentOutOfRangeException(nameof(worldXMeters), $"Cell ({cellX}, {cellZ}) lies outside grid bounds.");

            Meter pad = Meter.Create(32.0);
            (int minCellX, int minCellZ) = WorldToMacroCell(worldXMeters - pad, worldZMeters - pad);
            (int maxCellX, int maxCellZ) = WorldToMacroCell(worldXMeters + pad, worldZMeters + pad);

            int totalTopo = 0;
            int totalCarved = 0;
            int totalSub = 0;
            int totalReused = 0;
            double totalMs = 0.0;
            int extraCells = 0;

            for (int cz = minCellZ; cz <= maxCellZ; cz++)
            {
                for (int cx = minCellX; cx <= maxCellX; cx++)
                {
                    if (cx == cellX && cz == cellZ)
                        continue;
                    if (Bounds is { } bCheck && !bCheck.ContainsCell(cx, cz))
                        continue;
                    MacroWatershedStats nbStats = DiscoverCell(cx, cz);
                    totalTopo += nbStats.LastDiscoveryNewlyTopographyCells;
                    totalCarved += nbStats.LastDiscoveryNewlyCarvedCells;
                    totalSub += nbStats.LastDiscoveryNewlyCarvedSubCells;
                    totalReused += nbStats.LastDiscoveryReusedCarvedSubCells;
                    totalMs += nbStats.LastDiscoveryMs;
                    extraCells++;
                }
            }

            MacroWatershedStats centerStats = DiscoverCell(cellX, cellZ);
            if (extraCells == 0)
                return centerStats;

            totalTopo += centerStats.LastDiscoveryNewlyTopographyCells;
            totalCarved += centerStats.LastDiscoveryNewlyCarvedCells;
            totalSub += centerStats.LastDiscoveryNewlyCarvedSubCells;
            totalReused += centerStats.LastDiscoveryReusedCarvedSubCells;
            totalMs += centerStats.LastDiscoveryMs;

            _lastStats = ComputeStats(
                totalTopo,
                totalCarved,
                totalSub,
                totalReused,
                centerStats.LastTargetMaxDischarge,
                totalMs,
                centerStats.GeologicCarveYearsApplied);
            return _lastStats;
        }
    }

    /// <summary>
    /// Begins progressive upstream watershed discovery and Fastscape valley carving at (worldX, worldZ)
    /// so callers can advance the 10,000-year carveout step-by-step via <see cref="StepProgressiveCarve"/>.
    /// </summary>
    public void BeginProgressiveDiscoveryAtWorld(Meter worldXMeters, Meter worldZMeters)
    {
        (int cellX, int cellZ) = WorldToMacroCell(worldXMeters, worldZMeters);
        BeginProgressiveDiscoveryCell(cellX, cellZ);
    }

    /// <summary>
    /// Discovers the upstream sub-basin feeding (<paramref name="cellX"/>, <paramref name="cellZ"/>), builds
    /// its raw topography and initial D8 drainage, and prepares Fastscape buffers at step 0 (Year 0).
    /// </summary>
    public void BeginProgressiveDiscoveryCell(int cellX, int cellZ)
    {
        lock (_mutationLock)
        {
            if (Bounds is { } b && !b.ContainsCell(cellX, cellZ))
                throw new ArgumentOutOfRangeException(nameof(cellX), $"Cell ({cellX}, {cellZ}) lies outside grid bounds.");

            if (IsProgressiveCarveActive)
                StepProgressiveCarve(_geologicCarveSteps - ProgressiveCarveStepIndex);

            _progStopwatch = Stopwatch.StartNew();
            _progTargetCellX = cellX;
            _progTargetCellZ = cellZ;
            LastTargetCellX = cellX;
            LastTargetCellZ = cellZ;

            if (!DiscoverSubBasinGraphOnly(
                    cellX, cellZ,
                    out int newlyTopoCells,
                    out int reusedCarvedSubCells))
            {
                _progStopwatch.Stop();
                _progActiveCount = 0;
                _progTotalNodes = 0;
                ProgressiveCarveStepIndex = _geologicCarveSteps;
                IsProgressiveCarveActive = false;
                DischargeM3PerSec cachedQ = GetMacroCellMaxDischarge(cellX, cellZ);
                _lastStats = ComputeStats(0, 0, 0, 0, cachedQ, _progStopwatch.Elapsed.TotalMilliseconds, ResolveAppliedCarveYears());
                return;
            }

            _progNewlyTopoCells = newlyTopoCells;
            _progReusedCarvedSubCells = reusedCarvedSubCells;

            if (!SetupFastscapeOnNewlyContributing(out _progActiveCount, out _progTotalNodes))
            {
                int fallbackCarvedCells = PublishNewlyContributingCarvedCells();
                _progNewlyCarvedCells = fallbackCarvedCells;
                _progStopwatch.Stop();
                ProgressiveCarveStepIndex = _geologicCarveSteps;
                IsProgressiveCarveActive = false;
                DischargeM3PerSec targetQ = GetMacroCellMaxDischarge(cellX, cellZ);
                _lastStats = ComputeStats(
                    newlyTopoCells, fallbackCarvedCells, _newlyContributingSubs.Count, reusedCarvedSubCells,
                    targetQ, _progStopwatch.Elapsed.TotalMilliseconds, 0f);
                return;
            }

            int newlyCarvedCells = PublishNewlyContributingCarvedCells();
            _progNewlyCarvedCells = newlyCarvedCells;

            Array.Clear(_fsIsLake, 0, _progTotalNodes);
            ProgressiveCarveStepIndex = 0;
            IsProgressiveCarveActive = true;
            DischargeM3PerSec initQ = GetMacroCellMaxDischarge(cellX, cellZ);
            _lastStats = ComputeStats(
                newlyTopoCells, newlyCarvedCells, _progActiveCount, reusedCarvedSubCells,
                initQ, _progStopwatch.Elapsed.TotalMilliseconds, 0f);
        }
    }

    /// <summary>
    /// Advances an active progressive Fastscape carveout by <paramref name="stepCount"/> steps
    /// (500 years per step by default). Returns true when all steps have completed.
    /// </summary>
    public bool StepProgressiveCarve(int stepCount = 1)
    {
        lock (_mutationLock)
        {
            if (!IsProgressiveCarveActive)
                return true;

            int stepsRemaining = _geologicCarveSteps - ProgressiveCarveStepIndex;
            int stepsToRun = Math.Clamp(stepCount, 0, stepsRemaining);
            double dtYears = (double)_geologicCarveTotalYears / _geologicCarveSteps;

            for (int s = 0; s < stepsToRun; s++)
            {
                RunFastscapeSingleStep(_progTotalNodes, dtYears);
                ProgressiveCarveStepIndex++;
            }

            if (stepsToRun > 0)
                WriteBackCarvedBedDeltas(_progActiveCount);

            bool complete = ProgressiveCarveStepIndex >= _geologicCarveSteps;
            if (complete)
            {
                IsProgressiveCarveActive = false;
                _progStopwatch?.Stop();
            }

            float appliedYears = _geologicCarveTotalYears * ((float)ProgressiveCarveStepIndex / _geologicCarveSteps);
            DischargeM3PerSec targetQ = GetMacroCellMaxDischarge(_progTargetCellX, _progTargetCellZ);
            _lastStats = ComputeStats(
                _progNewlyTopoCells,
                _progNewlyCarvedCells,
                _progActiveCount,
                _progReusedCarvedSubCells,
                targetQ,
                _progStopwatch?.Elapsed.TotalMilliseconds ?? 0.0,
                appliedYears);
            return complete;
        }
    }

    /// <summary>
    /// Fills lightweight float/byte arrays with the current macro-cell states and 16x16 sub-cell
    /// elevation, carved incision delta, discharge, and lake depth over a macro-cell window.
    /// </summary>
    public void FillMapSnapshot(
        int minCellX,
        int minCellZ,
        int cellsX,
        int cellsZ,
        byte[] cellStates,
        float[] elevMeters,
        float[] carvedDeltaMeters,
        float[] dischargeM3PerSec,
        float[] lakeDepthMeters)
    {
        if (cellsX <= 0) throw new ArgumentOutOfRangeException(nameof(cellsX));
        if (cellsZ <= 0) throw new ArgumentOutOfRangeException(nameof(cellsZ));
        int cellCount = cellsX * cellsZ;
        int subW = cellsX * SubCellsPerMacroAxis;
        int subCount = subW * (cellsZ * SubCellsPerMacroAxis);
        if (cellStates.Length < cellCount)
            throw new ArgumentException($"cellStates length must be >= {cellCount}.", nameof(cellStates));
        if (elevMeters.Length < subCount || carvedDeltaMeters.Length < subCount
            || dischargeM3PerSec.Length < subCount || lakeDepthMeters.Length < subCount)
            throw new ArgumentException($"Sub-cell arrays must each have length >= {subCount}.");

        lock (_mutationLock)
        {
            for (int czOff = 0; czOff < cellsZ; czOff++)
            {
                int cz = minCellZ + czOff;
                for (int cxOff = 0; cxOff < cellsX; cxOff++)
                {
                    int cx = minCellX + cxOff;
                    bool inBounds = Bounds is not { } b || b.ContainsCell(cx, cz);
                    MacroCellData? cell = null;
                    if (inBounds)
                        _cells.TryGetValue((cx, cz), out cell);

                    cellStates[czOff * cellsX + cxOff] = (byte)(cell?.State ?? MacroCellState.Undiscovered);
                    int subBaseX = cxOff * SubCellsPerMacroAxis;
                    int subBaseZ = czOff * SubCellsPerMacroAxis;

                    if (cell == null)
                    {
                        for (int lz = 0; lz < SubCellsPerMacroAxis; lz++)
                        {
                            int dstRow = (subBaseZ + lz) * subW + subBaseX;
                            Array.Clear(elevMeters, dstRow, SubCellsPerMacroAxis);
                            Array.Clear(carvedDeltaMeters, dstRow, SubCellsPerMacroAxis);
                            Array.Clear(dischargeM3PerSec, dstRow, SubCellsPerMacroAxis);
                            Array.Clear(lakeDepthMeters, dstRow, SubCellsPerMacroAxis);
                        }
                        continue;
                    }

                    for (int lz = 0; lz < SubCellsPerMacroAxis; lz++)
                    {
                        int srcRow = lz * SubCellsPerMacroAxis;
                        int dstRow = (subBaseZ + lz) * subW + subBaseX;
                        for (int lx = 0; lx < SubCellsPerMacroAxis; lx++)
                        {
                            int srcIdx = srcRow + lx;
                            int dstIdx = dstRow + lx;
                            double rawBed = cell.RawBedElevMeters[srcIdx].ToDisplayDouble();
                            double carved = cell.CarvedBedDeltaMeters[srcIdx].ToDisplayDouble();
                            elevMeters[dstIdx] = (float)(rawBed + carved);
                            carvedDeltaMeters[dstIdx] = (float)carved;
                            dischargeM3PerSec[dstIdx] = (float)cell.DischargeM3PerSec[srcIdx].ToDisplayDouble();
                            lakeDepthMeters[dstIdx] = (float)cell.LakeDepthMeters[srcIdx].ToDisplayDouble();
                        }
                    }
                }
            }
        }
    }

    /// <summary>
    /// Materializes cheap topography (<see cref="MacroCellState.TopographyOnly"/>) for a single macro-cell
    /// without computing hydrology or fluvial carving.
    /// </summary>
    public bool BuildTopography(int cellX, int cellZ)
    {
        lock (_mutationLock)
        {
            if (Bounds is { } b && !b.ContainsCell(cellX, cellZ))
                throw new ArgumentOutOfRangeException(nameof(cellX), $"Cell ({cellX}, {cellZ}) lies outside grid bounds.");

            if (_cells.ContainsKey((cellX, cellZ)))
                return false;

            var cell = new MacroCellData(cellX, cellZ);
            int sub0X = MacroToSub0(cellX);
            int sub0Z = MacroToSub0(cellZ);

            for (int lz = 0; lz < SubCellsPerMacroAxis; lz++)
            {
                int wz = sub0Z + lz;
                double zMeters = (wz + 0.5) * SubCellSizeD;
                Meter zM = Meter.Create(zMeters);
                int row = lz * SubCellsPerMacroAxis;

                for (int lx = 0; lx < SubCellsPerMacroAxis; lx++)
                {
                    int wx = sub0X + lx;
                    double xMeters = (wx + 0.5) * SubCellSizeD;
                    Meter xM = Meter.Create(xMeters);
                    int idx = row + lx;

                    SampleSubCellProperties(
                        xM, zM,
                        out double rawElev, out double runoffRateMps,
                        out double strengthMpa, out double soilThicknessM,
                        out double fractureFrac, out double erodibility);

                    cell.RawBedElevMeters[idx] = Fraction.Of(rawElev);
                    cell.FilledSurfaceElevMeters[idx] = Fraction.Of(rawElev);
                    cell.LakeSurfaceElevMeters[idx] = Fraction.Of(rawElev);
                    cell.LakeDepthMeters[idx] = Fraction.Zero;
                    cell.RockStrengthMpa[idx] = (float)strengthMpa;
                    cell.SoilThicknessMeters[idx] = (float)soilThicknessM;
                    cell.FractureWeaknessFrac[idx] = Fraction.Of(fractureFrac);
                    cell.BedrockErodibility[idx] = Fraction.Of(erodibility);
                    cell.LocalRunoffM3PerSec[idx] = Fraction.Of(runoffRateMps * SubCellAreaM2);
                }
            }

            _cells[(cellX, cellZ)] = cell;
            _loadedCells.Add(cell);
            return true;
        }
    }

    /// <summary>
    /// Discovers and carves the exact upstream edge-connected watershed feeding (<paramref name="cellX"/>, <paramref name="cellZ"/>),
    /// reusing any already-carved upstream sub-cells and pruning unrelated valleys via interior D8 sub-basin checks.
    /// </summary>
    public MacroWatershedStats DiscoverCell(int cellX, int cellZ)
    {
        lock (_mutationLock)
        {
            if (Bounds is { } b && !b.ContainsCell(cellX, cellZ))
                throw new ArgumentOutOfRangeException(nameof(cellX), $"Cell ({cellX}, {cellZ}) lies outside grid bounds.");

            if (IsProgressiveCarveActive)
                StepProgressiveCarve(_geologicCarveSteps - ProgressiveCarveStepIndex);

            var sw = Stopwatch.StartNew();
            LastTargetCellX = cellX;
            LastTargetCellZ = cellZ;

            if (!DiscoverSubBasinGraphOnly(
                    cellX, cellZ,
                    out int newlyTopoCells,
                    out int reusedCarvedSubCells))
            {
                sw.Stop();
                DischargeM3PerSec cachedQ = GetMacroCellMaxDischarge(cellX, cellZ);
                _lastStats = ComputeStats(0, 0, 0, 0, cachedQ, sw.Elapsed.TotalMilliseconds, ResolveAppliedCarveYears());
                return _lastStats;
            }

            RunFastscapeOnNewlyContributing();
            int newlyCarvedCells = PublishNewlyContributingCarvedCells();

            sw.Stop();
            DischargeM3PerSec targetQ = GetMacroCellMaxDischarge(cellX, cellZ);
            _lastStats = ComputeStats(
                newlyTopoCells,
                newlyCarvedCells,
                _newlyContributingSubs.Count,
                reusedCarvedSubCells,
                targetQ,
                sw.Elapsed.TotalMilliseconds,
                ResolveAppliedCarveYears());
            return _lastStats;
        }
    }

    private bool DiscoverSubBasinGraphOnly(
        int cellX,
        int cellZ,
        out int newlyTopoCells,
        out int reusedCarvedSubCells)
    {
        newlyTopoCells = 0;
        reusedCarvedSubCells = 0;

        if (BuildTopography(cellX, cellZ))
            newlyTopoCells++;

        MacroCellData targetCell = _cells[(cellX, cellZ)];
        if (targetCell.AllSubCellsCarved)
            return false;

        // Wave-based Priority-Flood + reverse-D8 expansion over only contributing boundary edges.
        while (true)
        {
            PrepareWaveBuffersAndNeighbors();
            RunLocalPriorityFloodOnLoaded();
            ComputeLoadedD8AndReverseGraph();

            Array.Clear(_workContributing, 0, _loadedCells.Count * SubCellsPerMacroCell);
            _bfsQueue.Clear();
            reusedCarvedSubCells = 0;

            int targetBase = targetCell.WaveCellIndex * SubCellsPerMacroCell;
            for (int i = 0; i < SubCellsPerMacroCell; i++)
            {
                if (targetCell.IsCarved[i])
                    continue;

                int workIdx = targetBase + i;
                _workContributing[workIdx] = true;
                _bfsQueue.Enqueue(workIdx);
            }

            List<(int CellX, int CellZ)> cellsToLoad = ExpandUpstreamAndFindBorderNeighbors(ref reusedCarvedSubCells);
            if (cellsToLoad.Count == 0 || _loadedCells.Count >= MaxLoadedCellsSafetyCap)
                break;

            for (int i = 0; i < cellsToLoad.Count; i++)
            {
                (int nx, int nz) = cellsToLoad[i];
                if (_loadedCells.Count >= MaxLoadedCellsSafetyCap)
                    break;
                if (BuildTopography(nx, nz))
                    newlyTopoCells++;
            }
        }

        // Collect newly discovered contributing sub-cells and sort strictly high-to-low by filled elevation.
        _newlyContributingSubs.Clear();
        int totalLoadedSubs = _loadedCells.Count * SubCellsPerMacroCell;
        for (int workIdx = 0; workIdx < totalLoadedSubs; workIdx++)
        {
            if (!_workContributing[workIdx])
                continue;

            MacroCellData cell = _loadedCells[workIdx >> 8];
            int localIdx = workIdx & 255;
            if (!cell.IsCarved[localIdx])
                _newlyContributingSubs.Add(workIdx);
        }

        _newlyContributingSubs.Sort((a, bIdx) =>
        {
            int cmp = _workFilledElevMeters[bIdx].CompareTo(_workFilledElevMeters[a]);
            return cmp != 0 ? cmp : _workCanonicalKey[a].CompareTo(_workCanonicalKey[bIdx]);
        });

        // Cache routing & lake surface heights, then accumulate runoff high-to-low.
        for (int i = 0; i < _newlyContributingSubs.Count; i++)
        {
            int workIdx = _newlyContributingSubs[i];
            MacroCellData cell = _loadedCells[workIdx >> 8];
            int localIdx = workIdx & 255;

            double rawBed = cell.RawBedElevMeters[localIdx].ToDisplayDouble();
            cell.FilledSurfaceElevMeters[localIdx] = Fraction.Of(_workFilledElevMeters[workIdx]);
            cell.LakeSurfaceElevMeters[localIdx] = Fraction.Of(_workLakeSurfaceElevMeters[workIdx]);
            cell.LakeDepthMeters[localIdx] = Fraction.Of(Math.Max(0.0, _workLakeSurfaceElevMeters[workIdx] - rawBed));
            cell.DischargeM3PerSec[localIdx] = cell.LocalRunoffM3PerSec[localIdx];

            int dnWork = _workDownstreamIdx[workIdx];
            if (dnWork >= 0)
            {
                (int dnSubX, int dnSubZ) = WorkIdxToWorldSub(dnWork);
                cell.HasDownstream[localIdx] = true;
                cell.DownstreamSubX[localIdx] = dnSubX;
                cell.DownstreamSubZ[localIdx] = dnSubZ;
            }
            else
            {
                cell.HasDownstream[localIdx] = false;
            }
        }

        for (int i = 0; i < _newlyContributingSubs.Count; i++)
        {
            int workIdx = _newlyContributingSubs[i];
            MacroCellData cell = _loadedCells[workIdx >> 8];
            int localIdx = workIdx & 255;
            (int sx, int sz) = LocalIdxToWorldSub(cell, localIdx);

            // Pull cached inflow from any already-carved immediate upstream neighbors.
            for (int d = 0; d < 8; d++)
            {
                int nx = sx + Dx8[d];
                int nz = sz + Dz8[d];
                if (TryGetLoadedSubCell(nx, nz, out MacroCellData? nCell, out int nLocalIdx)
                    && nCell!.IsCarved[nLocalIdx]
                    && nCell.HasDownstream[nLocalIdx]
                    && nCell.DownstreamSubX[nLocalIdx] == sx
                    && nCell.DownstreamSubZ[nLocalIdx] == sz)
                {
                    cell.DischargeM3PerSec[localIdx] = cell.DischargeM3PerSec[localIdx] + nCell.DischargeM3PerSec[nLocalIdx];
                }
            }

            // Route accumulated Q downstream to any newly carved downstream neighbor.
            int dnWork = _workDownstreamIdx[workIdx];
            if (dnWork >= 0 && _workContributing[dnWork])
            {
                MacroCellData dnCell = _loadedCells[dnWork >> 8];
                int dnLocalIdx = dnWork & 255;
                if (!dnCell.IsCarved[dnLocalIdx])
                    dnCell.DischargeM3PerSec[dnLocalIdx] = dnCell.DischargeM3PerSec[dnLocalIdx] + cell.DischargeM3PerSec[localIdx];
            }
        }

        return true;
    }

    private int PublishNewlyContributingCarvedCells()
    {
        // Ensure all CarvedBedDeltaMeters / discharge / routing writes are visible to concurrent
        // lock-free chunk readers before publishing IsCarved = true and HydrologyCarved state.
        Thread.MemoryBarrier();
        int newlyCarvedCells = 0;
        for (int i = 0; i < _newlyContributingSubs.Count; i++)
        {
            int workIdx = _newlyContributingSubs[i];
            MacroCellData cell = _loadedCells[workIdx >> 8];
            int localIdx = workIdx & 255;
            if (!cell.IsCarved[localIdx])
            {
                cell.IsCarved[localIdx] = true;
                cell.CarvedSubCellCount++;
            }

            if (cell.State != MacroCellState.HydrologyCarved)
            {
                cell.State = MacroCellState.HydrologyCarved;
                newlyCarvedCells++;
            }
        }
        return newlyCarvedCells;
    }

    /// <summary>Bilinearly samples carved bed incision delta (negative metres) at any world (X, Z) without mutating grid state.</summary>
    public Meter SampleCarvedBedDeltaMeters(Meter worldXMeters, Meter worldZMeters)
        => Meter.Create(SampleBilinear(worldXMeters, worldZMeters, static (c, idx) => c.CarvedBedDeltaMeters[idx].ToDisplayDouble(), 0.0, independentFallback: true));

    /// <summary>Bilinearly samples macro stream discharge (m^3/s) at any world (X, Z) without mutating grid state.</summary>
    public DischargeM3PerSec SampleMacroDischarge(Meter worldXMeters, Meter worldZMeters)
        => DischargeM3PerSec.M3PerSec(Math.Max(0.0, SampleBilinear(worldXMeters, worldZMeters, static (c, idx) => c.DischargeM3PerSec[idx].ToDisplayDouble(), 0.0, independentFallback: true)));

    /// <summary>Bilinearly samples filled lake water surface height (m) at any world (X, Z) without mutating grid state.</summary>
    public Meter SampleLakeSurfaceElevMeters(Meter worldXMeters, Meter worldZMeters)
    {
        double fallback = _sampleRawElevationMeters(worldXMeters, worldZMeters).Meters().ToDisplayDouble();
        return Meter.Create(SampleBilinear(worldXMeters, worldZMeters, static (c, idx) => c.LakeSurfaceElevMeters[idx].ToDisplayDouble(), fallback, independentFallback: false));
    }

    /// <summary>Bilinearly samples filled lake depth (m) at any world (X, Z) without mutating grid state.</summary>
    public Meter SampleLakeDepthMeters(Meter worldXMeters, Meter worldZMeters)
        => Meter.Create(Math.Max(0.0, SampleBilinear(worldXMeters, worldZMeters, static (c, idx) => c.LakeDepthMeters[idx].ToDisplayDouble(), 0.0, independentFallback: true)));

    public DischargeM3PerSec GetMacroCellMaxDischarge(int cellX, int cellZ)
    {
        if (!_cells.TryGetValue((cellX, cellZ), out MacroCellData? cell))
            return DischargeM3PerSec.Zero;

        double maxQ = 0.0;
        for (int i = 0; i < SubCellsPerMacroCell; i++)
        {
            double q = cell.DischargeM3PerSec[i].ToDisplayDouble();
            if (q > maxQ)
                maxQ = q;
        }
        return DischargeM3PerSec.M3PerSec(maxQ);
    }

    public bool IsSubCellCarved(int worldSubX, int worldSubZ)
        => TryGetLoadedSubCell(worldSubX, worldSubZ, out MacroCellData? cell, out int idx) && cell!.IsCarved[idx];

    /// <summary>
    /// Reads the cached Priority-Flood + D8 downstream sub-cell target for a carved sub-cell,
    /// without computing or mutating grid state.
    /// </summary>
    public bool TryGetSubCellDownstream(int worldSubX, int worldSubZ, out int downstreamSubX, out int downstreamSubZ)
    {
        if (TryGetLoadedSubCell(worldSubX, worldSubZ, out MacroCellData? cell, out int idx)
            && cell!.IsCarved[idx]
            && cell.HasDownstream[idx])
        {
            downstreamSubX = cell.DownstreamSubX[idx];
            downstreamSubZ = cell.DownstreamSubZ[idx];
            return true;
        }

        downstreamSubX = 0;
        downstreamSubZ = 0;
        return false;
    }

    public Meter GetSubCellRawBedElevMeters(int worldSubX, int worldSubZ)
        => TryGetLoadedSubCell(worldSubX, worldSubZ, out MacroCellData? cell, out int idx)
            ? Meter.Meters(cell!.RawBedElevMeters[idx])
            : Meter.Zero;

    public Meter GetSubCellFilledSurfaceElevMeters(int worldSubX, int worldSubZ)
        => TryGetLoadedSubCell(worldSubX, worldSubZ, out MacroCellData? cell, out int idx)
            ? Meter.Meters(cell!.FilledSurfaceElevMeters[idx])
            : Meter.Zero;

    public Meter GetSubCellLakeSurfaceElevMeters(int worldSubX, int worldSubZ)
        => TryGetLoadedSubCell(worldSubX, worldSubZ, out MacroCellData? cell, out int idx)
            ? Meter.Meters(cell!.LakeSurfaceElevMeters[idx])
            : Meter.Zero;

    public Meter GetSubCellLakeDepthMeters(int worldSubX, int worldSubZ)
        => TryGetLoadedSubCell(worldSubX, worldSubZ, out MacroCellData? cell, out int idx)
            ? Meter.Meters(cell!.LakeDepthMeters[idx])
            : Meter.Zero;

    public DischargeM3PerSec GetSubCellDischarge(int worldSubX, int worldSubZ)
        => TryGetLoadedSubCell(worldSubX, worldSubZ, out MacroCellData? cell, out int idx)
            ? DischargeM3PerSec.M3PerSec(cell!.DischargeM3PerSec[idx])
            : DischargeM3PerSec.Zero;

    public Meter GetSubCellCarvedBedDeltaMeters(int worldSubX, int worldSubZ)
        => TryGetLoadedSubCell(worldSubX, worldSubZ, out MacroCellData? cell, out int idx)
            ? Meter.Meters(cell!.CarvedBedDeltaMeters[idx])
            : Meter.Zero;

    public float GetSubCellRockStrengthMpa(int worldSubX, int worldSubZ)
        => TryGetLoadedSubCell(worldSubX, worldSubZ, out MacroCellData? cell, out int idx)
            ? cell!.RockStrengthMpa[idx]
            : 0f;

    public Fraction GetSubCellFractureWeaknessFrac(int worldSubX, int worldSubZ)
        => TryGetLoadedSubCell(worldSubX, worldSubZ, out MacroCellData? cell, out int idx)
            ? cell!.FractureWeaknessFrac[idx]
            : Fraction.Zero;

    /// <summary>
    /// Solves Priority-Flood + D8 runoff accumulation + fluvial carving simultaneously over the entire
    /// bounded domain (<see cref="Bounds"/>) as the exact mathematical reference for unit tests.
    /// </summary>
    public MacroGroundTruthResult SolveBoundedGroundTruth()
    {
        if (Bounds is not { } b)
            throw new InvalidOperationException("SolveBoundedGroundTruth requires MacroGridBounds to be configured.");

        int worldSubX = b.CellsX * SubCellsPerMacroAxis;
        int worldSubZ = b.CellsZ * SubCellsPerMacroAxis;
        int subCount = worldSubX * worldSubZ;

        var rawBed = new double[subCount];
        var filled = new double[subCount];
        var lakeSurface = new double[subCount];
        var lakeDepth = new double[subCount];
        var discharge = new double[subCount];
        var carvedDelta = new double[subCount];
        var downstream = new int[subCount];
        var localAreaM2 = new double[subCount];
        var erodibility = new double[subCount];
        var rockStrengthMpa = new float[subCount];
        var soilThicknessM = new float[subCount];
        var visited = new bool[subCount];

        int sub0X = MacroToSub0(b.MinCellX);
        int sub0Z = MacroToSub0(b.MinCellZ);

        for (int lz = 0; lz < worldSubZ; lz++)
        {
            int wz = sub0Z + lz;
            Meter zM = Meter.Create((wz + 0.5) * SubCellSizeD);
            int row = lz * worldSubX;

            for (int lx = 0; lx < worldSubX; lx++)
            {
                int wx = sub0X + lx;
                Meter xM = Meter.Create((wx + 0.5) * SubCellSizeD);
                int idx = row + lx;

                SampleSubCellProperties(
                    xM, zM,
                    out double rawElev, out double runoffRateMps,
                    out double strength, out double soil,
                    out _, out double erod);

                rawBed[idx] = rawElev;
                discharge[idx] = runoffRateMps * SubCellAreaM2;
                localAreaM2[idx] = (runoffRateMps / BaseRunoffRateMps) * SubCellAreaM2;
                erodibility[idx] = erod;
                rockStrengthMpa[idx] = (float)strength;
                soilThicknessM[idx] = (float)soil;
                downstream[idx] = -1;
            }
        }

        // Barnes (2014) Priority-Flood + epsilon seeded on domain boundary.
        _heapCount = 0;
        for (int lz = 0; lz < worldSubZ; lz++)
        {
            int wz = sub0Z + lz;
            for (int lx = 0; lx < worldSubX; lx++)
            {
                if (lx == 0 || lx == worldSubX - 1 || lz == 0 || lz == worldSubZ - 1)
                {
                    int idx = lz * worldSubX + lx;
                    visited[idx] = true;
                    filled[idx] = rawBed[idx];
                    lakeSurface[idx] = rawBed[idx];
                    HeapPush(idx, filled[idx], PackCanonicalSubKey(sub0X + lx, wz));
                }
            }
        }

        while (_heapCount > 0)
        {
            HeapPop(out int curIdx, out double curFilled);
            double curLakeSurface = lakeSurface[curIdx];
            int cx = curIdx % worldSubX;
            int cz = curIdx / worldSubX;

            for (int d = 0; d < 8; d++)
            {
                int nx = cx + Dx8[d];
                int nz = cz + Dz8[d];
                if ((uint)nx >= (uint)worldSubX || (uint)nz >= (uint)worldSubZ)
                    continue;
                int nIdx = nz * worldSubX + nx;
                if (visited[nIdx])
                    continue;

                visited[nIdx] = true;
                double rawN = rawBed[nIdx];
                double minNext = curFilled + PriorityFloodEpsilonMeters;
                if (rawN <= minNext)
                {
                    filled[nIdx] = minNext;
                    lakeSurface[nIdx] = Math.Max(rawN, curLakeSurface);
                }
                else
                {
                    filled[nIdx] = rawN;
                    lakeSurface[nIdx] = rawN;
                }
                lakeDepth[nIdx] = Math.Max(0.0, lakeSurface[nIdx] - rawN);
                HeapPush(nIdx, filled[nIdx], PackCanonicalSubKey(sub0X + nx, sub0Z + nz));
            }
        }

        // Steepest-descent D8 downstream links with canonical (worldSubZ, worldSubX) tie-breaking.
        for (int lz = 0; lz < worldSubZ; lz++)
        {
            int row = lz * worldSubX;
            for (int lx = 0; lx < worldSubX; lx++)
            {
                int idx = row + lx;
                if (lx == 0 || lx == worldSubX - 1 || lz == 0 || lz == worldSubZ - 1)
                {
                    downstream[idx] = -1;
                    continue;
                }

                int bestIdx = -1;
                double bestSlope = 0.0;
                double centerElev = filled[idx];
                for (int d = 0; d < 8; d++)
                {
                    int nx = lx + Dx8[d];
                    int nz = lz + Dz8[d];
                    if ((uint)nx >= (uint)worldSubX || (uint)nz >= (uint)worldSubZ)
                        continue;
                    int nIdx = nz * worldSubX + nx;
                    double drop = centerElev - filled[nIdx];
                    if (drop <= 0.0)
                        continue;
                    double slope = drop / Dist8Meters[d];
                    if (slope > bestSlope || (slope == bestSlope && bestIdx >= 0 && nIdx < bestIdx))
                    {
                        bestSlope = slope;
                        bestIdx = nIdx;
                    }
                }
                downstream[idx] = bestIdx;
            }
        }

        var order = new int[subCount];
        for (int i = 0; i < subCount; i++)
            order[i] = i;
        Array.Sort(order, (a, bIdx) =>
        {
            int cmp = filled[bIdx].CompareTo(filled[a]);
            return cmp != 0 ? cmp : a.CompareTo(bIdx);
        });

        for (int i = 0; i < subCount; i++)
        {
            int s = order[i];
            int dn = downstream[s];
            if (dn >= 0)
                discharge[dn] += discharge[s];
        }

        // Run identical multi-thousand-year Braun & Willett (2013) Fastscape + hillslope diffusion over the bounded box.
        if (_geologicCarveTotalYears > 0f && _geologicCarveSteps > 0)
        {
            EnsureFastscapeBuffers(subCount);
            for (int lz = 0; lz < worldSubZ; lz++)
            {
                int row = lz * worldSubX;
                for (int lx = 0; lx < worldSubX; lx++)
                {
                    int idx = row + lx;
                    bool isBorder = lx == 0 || lx == worldSubX - 1 || lz == 0 || lz == worldSubZ - 1;
                    _fsCanonicalKey[idx] = PackCanonicalSubKey(sub0X + lx, sub0Z + lz);
                    _fsZRaw[idx] = rawBed[idx];
                    _fsZCarved[idx] = rawBed[idx];
                    _fsIsFixed[idx] = isBorder;
                    _fsLocalAreaM2[idx] = localAreaM2[idx];
                    _fsPreCarvedInflowAreaM2[idx] = 0.0;
                    _fsErodScale[idx] = Math.Sqrt(Math.Max(0.01, erodibility[idx]));
                    _fsKappaEff[idx] = ComputeHillslopeKappaM2PerYr(soilThicknessM[idx], rockStrengthMpa[idx]);

                    int baseN = idx << 3;
                    for (int d = 0; d < 8; d++)
                    {
                        int nx = lx + Dx8[d];
                        int nz = lz + Dz8[d];
                        _fsNeighborIdx[baseN + d] = ((uint)nx < (uint)worldSubX && (uint)nz < (uint)worldSubZ)
                            ? nz * worldSubX + nx
                            : -1;
                    }
                }
            }

            RunFastscapeCore(subCount);
            for (int i = 0; i < subCount; i++)
                carvedDelta[i] = Math.Min(0.0, _fsZCarved[i] - _fsZRaw[i]);
        }

        var rawBedT = new Meter[subCount];
        var filledT = new Meter[subCount];
        var lakeSurfaceT = new Meter[subCount];
        var lakeDepthT = new Meter[subCount];
        var dischargeT = new DischargeM3PerSec[subCount];
        var carvedDeltaT = new Meter[subCount];
        for (int i = 0; i < subCount; i++)
        {
            rawBedT[i] = Meter.Create(rawBed[i]);
            filledT[i] = Meter.Create(filled[i]);
            lakeSurfaceT[i] = Meter.Create(lakeSurface[i]);
            lakeDepthT[i] = Meter.Create(lakeDepth[i]);
            dischargeT[i] = DischargeM3PerSec.M3PerSec(discharge[i]);
            carvedDeltaT[i] = Meter.Create(carvedDelta[i]);
        }

        return new MacroGroundTruthResult(
            b,
            worldSubX,
            worldSubZ,
            rawBedT,
            filledT,
            lakeSurfaceT,
            lakeDepthT,
            dischargeT,
            carvedDeltaT,
            downstream);
    }

    public Fraction ComputeMaxRelativeDischargeErrorFrac(MacroGroundTruthResult groundTruth)
    {
        if (groundTruth is null)
            throw new ArgumentNullException(nameof(groundTruth));

        lock (_mutationLock)
        {
            double maxRelErr = 0.0;
            for (int c = 0; c < _loadedCells.Count; c++)
            {
                MacroCellData cell = _loadedCells[c];
                if (!groundTruth.Bounds.ContainsCell(cell.CellX, cell.CellZ))
                    continue;

                int sub0X = MacroToSub0(cell.CellX);
                int sub0Z = MacroToSub0(cell.CellZ);
                for (int lz = 0; lz < SubCellsPerMacroAxis; lz++)
                {
                    int row = lz * SubCellsPerMacroAxis;
                    for (int lx = 0; lx < SubCellsPerMacroAxis; lx++)
                    {
                        int localIdx = row + lx;
                        if (!cell.IsCarved[localIdx])
                            continue;

                        double qSim = cell.DischargeM3PerSec[localIdx].ToDisplayDouble();
                        double qTruth = groundTruth.GetDischargeFracAt(sub0X + lx, sub0Z + lz).ToDisplayDouble();
                        if (qTruth > 1e-6)
                        {
                            double rel = Math.Abs(qSim - qTruth) / qTruth;
                            if (rel > maxRelErr)
                                maxRelErr = rel;
                        }
                    }
                }
            }
            return Fraction.Of(maxRelErr);
        }
    }

    private void SampleSubCellProperties(
        Meter xM,
        Meter zM,
        out double rawElev,
        out double runoffRateMps,
        out double strengthMpa,
        out double soilThicknessM,
        out double fractureFrac,
        out double erodibility)
    {
        rawElev = _sampleRawElevationMeters(xM, zM).Meters().ToDisplayDouble();
        double effectiveAsl = ResolveEffectiveAslMeters(xM, zM, rawElev);

        strengthMpa = 7.0;
        soilThicknessM = 0.65;
        fractureFrac = 0.0;
        erodibility = 1.0;
        if (_geology != null)
        {
            RockiesGeologySample geo = _geology.SampleAtRaw(xM, zM, _sampleRawElevationMeters);
            strengthMpa = geo.RockTensileStrengthMpa;
            soilThicknessM = geo.RegolithSoilThicknessMeters.Meters().ToDisplayDouble();
            fractureFrac = geo.FractureWeaknessFrac.ToDisplayDouble();
            erodibility = geo.BedrockErodibilityFactor;
        }

        // Caine (1996) / Niwot Ridge elevation-dependent Rockies runoff rate (m/s).
        double elevFrac = Math.Clamp((effectiveAsl - 2600.0) / 1450.0, 0.0, 1.0);
        runoffRateMps = (0.085 + 0.265 * Math.Pow(elevFrac, 1.25)) * 1e-6;
    }

    private double SampleBilinear(
        Meter worldXMeters,
        Meter worldZMeters,
        Func<MacroCellData, int, double> selector,
        double fallbackValue,
        bool independentFallback)
    {
        double fx = worldXMeters.Meters().ToDisplayDouble() / SubCellSizeD - 0.5;
        double fz = worldZMeters.Meters().ToDisplayDouble() / SubCellSizeD - 0.5;
        int sx0 = (int)Math.Floor(fx);
        int sz0 = (int)Math.Floor(fz);
        double tx = fx - sx0;
        double tz = fz - sz0;

        double c00 = SampleCarvedOrFallback(sx0, sz0, selector, fallbackValue);
        double otherFallback = independentFallback ? fallbackValue : c00;
        double c10 = SampleCarvedOrFallback(sx0 + 1, sz0, selector, otherFallback);
        double c01 = SampleCarvedOrFallback(sx0, sz0 + 1, selector, otherFallback);
        double c11 = SampleCarvedOrFallback(sx0 + 1, sz0 + 1, selector, otherFallback);

        double top = c00 + (c10 - c00) * tx;
        double bot = c01 + (c11 - c01) * tx;
        return top + (bot - top) * tz;
    }

    private double SampleCarvedOrFallback(
        int worldSubX,
        int worldSubZ,
        Func<MacroCellData, int, double> selector,
        double fallbackValue)
    {
        if (TryGetLoadedSubCell(worldSubX, worldSubZ, out MacroCellData? cell, out int idx) && cell!.IsCarved[idx])
            return selector(cell, idx);
        return fallbackValue;
    }

    private double ResolveEffectiveAslMeters(Meter xM, Meter zM, double rawElevMeters)
    {
        if (_sampleEffectiveAslMeters != null)
            return _sampleEffectiveAslMeters(xM, zM).Meters().ToDisplayDouble();
        if (_geology != null)
            return _geology.SampleEffectiveAslMeters(Meter.Create(rawElevMeters)).Meters().ToDisplayDouble();
        if (rawElevMeters >= 1500.0)
            return rawElevMeters;
        return 2820.0 + rawElevMeters * 3.5;
    }

    private void PrepareWaveBuffersAndNeighbors()
    {
        for (int i = 0; i < _loadedCells.Count; i++)
        {
            MacroCellData cell = _loadedCells[i];
            cell.WaveCellIndex = i;
            for (int dcz = -1; dcz <= 1; dcz++)
            {
                for (int dcx = -1; dcx <= 1; dcx++)
                {
                    _cells.TryGetValue((cell.CellX + dcx, cell.CellZ + dcz), out MacroCellData? nb);
                    cell.WaveNeighbors[(dcz + 1) * 3 + (dcx + 1)] = nb;
                }
            }
        }

        int needed = _loadedCells.Count * SubCellsPerMacroCell;
        if (_workFilledElevMeters.Length < needed)
        {
            int cap = Math.Max(needed, _workFilledElevMeters.Length * 2);
            _workFilledElevMeters = new double[cap];
            _workLakeSurfaceElevMeters = new double[cap];
            _workCanonicalKey = new long[cap];
            _workDownstreamIdx = new int[cap];
            _workVisited = new bool[cap];
            _workContributing = new bool[cap];
            _workReverseHead = new int[cap];
            _workReverseNext = new int[cap];
            _workToFsIdx = new int[cap];
        }
    }

    private void EnsureFastscapeBuffers(int neededNodes)
    {
        if (_fsZRaw.Length >= neededNodes)
            return;

        int cap = Math.Max(neededNodes, Math.Max(4096, _fsZRaw.Length * 2));
        Array.Resize(ref _fsWorkIdx, cap);
        Array.Resize(ref _fsCanonicalKey, cap);
        Array.Resize(ref _fsNeighborIdx, cap * 8);
        Array.Resize(ref _fsZRaw, cap);
        Array.Resize(ref _fsZCarved, cap);
        Array.Resize(ref _fsDiffElev, cap);
        Array.Resize(ref _fsFilled, cap);
        Array.Resize(ref _fsLocalAreaM2, cap);
        Array.Resize(ref _fsPreCarvedInflowAreaM2, cap);
        Array.Resize(ref _fsAreaM2, cap);
        Array.Resize(ref _fsErodScale, cap);
        Array.Resize(ref _fsKappaEff, cap);
        Array.Resize(ref _fsIsFixed, cap);
        Array.Resize(ref _fsVisited, cap);
        Array.Resize(ref _fsIsLake, cap);
        Array.Resize(ref _fsPopOrder, cap);
        Array.Resize(ref _fsReceiver, cap);
        Array.Resize(ref _fsReceiverDist, cap);
    }

    private void RunFastscapeOnNewlyContributing()
    {
        if (!SetupFastscapeOnNewlyContributing(out int activeCount, out int totalNodes))
            return;

        RunFastscapeCore(totalNodes);
        WriteBackCarvedBedDeltas(activeCount);
    }

    private void WriteBackCarvedBedDeltas(int activeCount)
    {
        if (activeCount <= 0)
            return;

        for (int i = 0; i < activeCount; i++)
        {
            int workIdx = _fsWorkIdx[i];
            MacroCellData cell = _loadedCells[workIdx >> 8];
            int localIdx = workIdx & 255;
            double delta = Math.Min(0.0, _fsZCarved[i] - _fsZRaw[i]);
            cell.CarvedBedDeltaMeters[localIdx] = Fraction.Of(delta);
        }
        CarveRevision++;
    }

    private bool SetupFastscapeOnNewlyContributing(out int activeCount, out int totalNodes)
    {
        activeCount = _newlyContributingSubs.Count;
        totalNodes = 0;
        if (activeCount == 0)
            return false;

        if (_geologicCarveTotalYears <= 0f || _geologicCarveSteps <= 0)
        {
            for (int i = 0; i < activeCount; i++)
            {
                int workIdx = _newlyContributingSubs[i];
                _loadedCells[workIdx >> 8].CarvedBedDeltaMeters[workIdx & 255] = Fraction.Zero;
            }
            return false;
        }

        int totalLoadedSubs = _loadedCells.Count * SubCellsPerMacroCell;
        if (_workToFsIdx.Length < totalLoadedSubs)
            _workToFsIdx = new int[totalLoadedSubs];
        Array.Fill(_workToFsIdx, -1, 0, totalLoadedSubs);

        // Assign compact indices 0..activeCount-1 for newly discovered contributing sub-cells,
        // and append 1-ring boundary neighbors as fixed base-level / already-carved receivers.
        totalNodes = activeCount;
        EnsureFastscapeBuffers(activeCount * 2 + 256);

        for (int i = 0; i < activeCount; i++)
        {
            int workIdx = _newlyContributingSubs[i];
            _workToFsIdx[workIdx] = i;
            _fsWorkIdx[i] = workIdx;
            _fsCanonicalKey[i] = _workCanonicalKey[workIdx];

            MacroCellData cell = _loadedCells[workIdx >> 8];
            int localIdx = workIdx & 255;
            int lx = localIdx & 15;
            int lz = localIdx >> 4;
            double raw = cell.RawBedElevMeters[localIdx].ToDisplayDouble();
            bool isDomainBoundary = IsWorldDomainBoundary(cell, lx, lz);

            _fsZRaw[i] = raw;
            _fsZCarved[i] = raw;
            _fsIsFixed[i] = isDomainBoundary;
            _fsLocalAreaM2[i] = (cell.LocalRunoffM3PerSec[localIdx].ToDisplayDouble() / BaseRunoffRateMps);
            _fsErodScale[i] = Math.Sqrt(Math.Max(0.01, cell.BedrockErodibility[localIdx].ToDisplayDouble()));
            _fsKappaEff[i] = ComputeHillslopeKappaM2PerYr(cell.SoilThicknessMeters[localIdx], cell.RockStrengthMpa[localIdx]);

            // Accumulate cached inflow drainage area from any already-carved upstream neighbors.
            double inflowAreaM2 = 0.0;
            (int sx, int sz) = LocalIdxToWorldSub(cell, localIdx);
            for (int d = 0; d < 8; d++)
            {
                if (!TryStepWorkNeighbor(cell, lx, lz, Dx8[d], Dz8[d], out int nWorkIdx))
                    continue;
                MacroCellData nCell = _loadedCells[nWorkIdx >> 8];
                int nLocal = nWorkIdx & 255;
                if (nCell.IsCarved[nLocal]
                    && _workToFsIdx[nWorkIdx] < 0 // already carved in a prior wave (never in _newlyContributingSubs)
                    && nCell.HasDownstream[nLocal]
                    && nCell.DownstreamSubX[nLocal] == sx
                    && nCell.DownstreamSubZ[nLocal] == sz)
                {
                    inflowAreaM2 += nCell.DischargeM3PerSec[nLocal].ToDisplayDouble() / BaseRunoffRateMps;
                }
            }
            _fsPreCarvedInflowAreaM2[i] = inflowAreaM2;
        }

        // Discover 1-ring fixed boundary nodes around the active set.
        for (int i = 0; i < activeCount; i++)
        {
            int workIdx = _fsWorkIdx[i];
            MacroCellData cell = _loadedCells[workIdx >> 8];
            int localIdx = workIdx & 255;
            int lx = localIdx & 15;
            int lz = localIdx >> 4;

            for (int d = 0; d < 8; d++)
            {
                if (!TryStepWorkNeighbor(cell, lx, lz, Dx8[d], Dz8[d], out int nWorkIdx))
                    continue;

                if (_workToFsIdx[nWorkIdx] >= 0)
                    continue;

                int bIdx = totalNodes++;
                if (bIdx >= _fsZRaw.Length)
                    EnsureFastscapeBuffers(totalNodes * 2);

                _workToFsIdx[nWorkIdx] = bIdx;
                _fsWorkIdx[bIdx] = nWorkIdx;
                _fsCanonicalKey[bIdx] = _workCanonicalKey[nWorkIdx];

                MacroCellData nCell = _loadedCells[nWorkIdx >> 8];
                int nLocal = nWorkIdx & 255;
                double nRaw = nCell.RawBedElevMeters[nLocal].ToDisplayDouble();
                double nDelta = nCell.CarvedBedDeltaMeters[nLocal].ToDisplayDouble();

                _fsZRaw[bIdx] = nRaw;
                _fsZCarved[bIdx] = nRaw + nDelta;
                _fsIsFixed[bIdx] = true;
                _fsLocalAreaM2[bIdx] = nCell.LocalRunoffM3PerSec[nLocal].ToDisplayDouble() / BaseRunoffRateMps;
                _fsPreCarvedInflowAreaM2[bIdx] = 0.0;
                _fsErodScale[bIdx] = 1.0;
                _fsKappaEff[bIdx] = 0.0;
            }
        }

        // Precompute flattened 8-neighbor graph once for all Fastscape iterations.
        for (int i = 0; i < totalNodes; i++)
        {
            int workIdx = _fsWorkIdx[i];
            MacroCellData cell = _loadedCells[workIdx >> 8];
            int localIdx = workIdx & 255;
            int lx = localIdx & 15;
            int lz = localIdx >> 4;
            int baseN = i << 3;

            for (int d = 0; d < 8; d++)
            {
                if (TryStepWorkNeighbor(cell, lx, lz, Dx8[d], Dz8[d], out int nWorkIdx))
                    _fsNeighborIdx[baseN + d] = _workToFsIdx[nWorkIdx];
                else
                    _fsNeighborIdx[baseN + d] = -1;
            }
        }

        return true;
    }

    private void RunFastscapeCore(int totalNodes)
    {
        double dtYears = (double)_geologicCarveTotalYears / _geologicCarveSteps;
        Array.Clear(_fsIsLake, 0, totalNodes);

        for (int step = 0; step < _geologicCarveSteps; step++)
            RunFastscapeSingleStep(totalNodes, dtYears);
    }

    private void RunFastscapeSingleStep(int totalNodes, double dtYears)
    {
        const double dxSq = SubCellSizeD * SubCellSizeD;

        // 1) Conservative 4-neighbor hillslope diffusion / valley widening (scaled by SoilThickness / RockStrength).
        for (int i = 0; i < totalNodes; i++)
        {
            if (_fsIsFixed[i] || _fsIsLake[i])
            {
                _fsDiffElev[i] = _fsZCarved[i];
                continue;
            }

            double zc = _fsZCarved[i];
            double sumDiff = 0.0;
            int baseN = i << 3;
            for (int c = 0; c < 8; c += 2)
            {
                int nb = _fsNeighborIdx[baseN + c];
                if (nb >= 0)
                    sumDiff += _fsZCarved[nb] - zc;
            }

            double r = Math.Min(0.20, _fsKappaEff[i] * dtYears / dxSq);
            double zNext = zc + r * sumDiff;
            _fsDiffElev[i] = Math.Max(_fsZRaw[i] - MaxCarvedIncisionMeters, zNext);
        }
        Array.Copy(_fsDiffElev, 0, _fsZCarved, 0, totalNodes);

        // 2) Barnes (2014) Priority-Flood + epsilon, recording exact outlet-to-headwater pop order.
        _heapCount = 0;
        for (int i = 0; i < totalNodes; i++)
        {
            bool fixedNode = _fsIsFixed[i];
            _fsVisited[i] = fixedNode;
            _fsFilled[i] = _fsZCarved[i];
            if (fixedNode)
                HeapPush(i, _fsFilled[i], _fsCanonicalKey[i]);
        }

        if (_heapCount == 0 && totalNodes > 0)
        {
            int minIdx = 0;
            for (int i = 1; i < totalNodes; i++)
            {
                if (_fsZCarved[i] < _fsZCarved[minIdx]
                    || (_fsZCarved[i] == _fsZCarved[minIdx] && _fsCanonicalKey[i] < _fsCanonicalKey[minIdx]))
                {
                    minIdx = i;
                }
            }
            _fsVisited[minIdx] = true;
            _fsFilled[minIdx] = _fsZCarved[minIdx];
            HeapPush(minIdx, _fsFilled[minIdx], _fsCanonicalKey[minIdx]);
        }

        int popCount = 0;
        while (_heapCount > 0)
        {
            HeapPop(out int cur, out double curFilled);
            _fsPopOrder[popCount++] = cur;

            int baseN = cur << 3;
            for (int d = 0; d < 8; d++)
            {
                int nb = _fsNeighborIdx[baseN + d];
                if (nb < 0 || _fsVisited[nb])
                    continue;

                _fsVisited[nb] = true;
                double zNb = _fsZCarved[nb];
                double minNext = curFilled + PriorityFloodEpsilonMeters;
                _fsFilled[nb] = zNb <= minNext ? minNext : zNb;
                HeapPush(nb, _fsFilled[nb], _fsCanonicalKey[nb]);
            }
        }

        // 3) Steepest-descent D8 receivers (canonical (worldSubZ, worldSubX) tie-breaking) + drainage area init.
        for (int i = 0; i < totalNodes; i++)
        {
            _fsAreaM2[i] = _fsLocalAreaM2[i] + _fsPreCarvedInflowAreaM2[i];
            if (_fsIsFixed[i])
            {
                _fsReceiver[i] = -1;
                _fsReceiverDist[i] = SubCellSizeD;
                continue;
            }

            double centerFilled = _fsFilled[i];
            int bestRec = -1;
            double bestSlope = 0.0;
            double bestDist = SubCellSizeD;
            int baseN = i << 3;
            for (int d = 0; d < 8; d++)
            {
                int nb = _fsNeighborIdx[baseN + d];
                if (nb < 0)
                    continue;
                double drop = centerFilled - _fsFilled[nb];
                if (drop <= 0.0)
                    continue;
                double dist = Dist8Meters[d];
                double slope = drop / dist;
                if (slope > bestSlope
                    || (slope == bestSlope && bestRec >= 0 && _fsCanonicalKey[nb] < _fsCanonicalKey[bestRec]))
                {
                    bestSlope = slope;
                    bestRec = nb;
                    bestDist = dist;
                }
            }
            _fsReceiver[i] = bestRec;
            _fsReceiverDist[i] = bestDist;
        }

        // Accumulate runoff-scaled drainage area A_i strictly headwater-to-outlet.
        for (int k = popCount - 1; k >= 0; k--)
        {
            int i = _fsPopOrder[k];
            int rec = _fsReceiver[i];
            if (rec >= 0)
                _fsAreaM2[rec] += _fsAreaM2[i];
        }

        // 4) Braun & Willett (2013) implicit stream-power incision strictly outlet-to-headwater.
        for (int k = 0; k < popCount; k++)
        {
            int i = _fsPopOrder[k];
            if (_fsIsFixed[i])
                continue;

            int rec = _fsReceiver[i];
            if (rec < 0)
                continue;

            bool isSubmergedLake = (_fsFilled[i] - _fsZCarved[i]) > 0.05;
            _fsIsLake[i] = isSubmergedLake;
            if (isSubmergedLake)
                continue;

            double localA = _fsLocalAreaM2[i];
            double areaRatio = localA > 1e-6 ? _fsAreaM2[i] / localA : 1.0;
            if (areaRatio <= 1.5)
                continue;

            double channelWeight = areaRatio >= 4.0 ? 1.0 : SmoothStep(1.5, 4.0, areaRatio);
            double zRecNew = _fsZCarved[rec];
            if (_fsZCarved[i] <= zRecNew)
                continue;

            double kEff = BaseStreamPowerKPerYear * _fsErodScale[i] * channelWeight;
            double alpha = kEff * Math.Sqrt(_fsAreaM2[i]) * dtYears / _fsReceiverDist[i];
            double zNext = (_fsZCarved[i] + alpha * zRecNew) / (1.0 + alpha);

            double minAllowed = _fsZRaw[i] - MaxCarvedIncisionMeters;
            if (zNext < minAllowed)
                zNext = minAllowed;

            _fsZCarved[i] = zNext;
        }
    }

    private static double ComputeHillslopeKappaM2PerYr(float soilThicknessMeters, float rockStrengthMpa)
    {
        double ratio = Math.Max(0.05, soilThicknessMeters) / Math.Max(0.5, rockStrengthMpa);
        double scale = Math.Clamp(ratio / 0.10, 0.15, 4.0);
        return BaseHillslopeKappaM2PerYr * scale;
    }

    private static double SmoothStep(double edge0, double edge1, double x)
    {
        double t = Math.Clamp((x - edge0) / (edge1 - edge0), 0.0, 1.0);
        return t * t * (3.0 - 2.0 * t);
    }

    private void RunLocalPriorityFloodOnLoaded()
    {
        _heapCount = 0;
        for (int c = 0; c < _loadedCells.Count; c++)
        {
            MacroCellData cell = _loadedCells[c];
            int baseWork = c * SubCellsPerMacroCell;
            int sub0X = MacroToSub0(cell.CellX);
            int sub0Z = MacroToSub0(cell.CellZ);
            for (int lz = 0; lz < SubCellsPerMacroAxis; lz++)
            {
                int wz = sub0Z + lz;
                int row = lz << 4;
                for (int lx = 0; lx < SubCellsPerMacroAxis; lx++)
                {
                    int localIdx = row + lx;
                    int workIdx = baseWork + localIdx;
                    double raw = cell.RawBedElevMeters[localIdx].ToDisplayDouble();
                    _workVisited[workIdx] = false;
                    _workFilledElevMeters[workIdx] = raw;
                    _workLakeSurfaceElevMeters[workIdx] = raw;
                    _workCanonicalKey[workIdx] = PackCanonicalSubKey(sub0X + lx, wz);
                }
            }
        }

        // Seed Priority-Flood on domain boundary edges and any loaded sub-cell touching an Undiscovered neighbor.
        for (int c = 0; c < _loadedCells.Count; c++)
        {
            MacroCellData cell = _loadedCells[c];
            int baseWork = c * SubCellsPerMacroCell;
            for (int lz = 0; lz < SubCellsPerMacroAxis; lz++)
            {
                for (int lx = 0; lx < SubCellsPerMacroAxis; lx++)
                {
                    int localIdx = (lz << 4) + lx;
                    int workIdx = baseWork + localIdx;

                    bool isBoundary = IsWorldDomainBoundary(cell, lx, lz);
                    if (!isBoundary)
                    {
                        for (int d = 0; d < 8; d++)
                        {
                            if (!TryStepWorkNeighbor(cell, lx, lz, Dx8[d], Dz8[d], out _))
                            {
                                isBoundary = true;
                                break;
                            }
                        }
                    }

                    if (isBoundary)
                    {
                        _workVisited[workIdx] = true;
                        HeapPush(workIdx, _workFilledElevMeters[workIdx], _workCanonicalKey[workIdx]);
                    }
                }
            }
        }

        while (_heapCount > 0)
        {
            HeapPop(out int curWorkIdx, out double curFilled);
            double curLakeSurface = _workLakeSurfaceElevMeters[curWorkIdx];
            MacroCellData cell = _loadedCells[curWorkIdx >> 8];
            int localIdx = curWorkIdx & 255;
            int lx = localIdx & 15;
            int lz = localIdx >> 4;

            for (int d = 0; d < 8; d++)
            {
                if (!TryStepWorkNeighbor(cell, lx, lz, Dx8[d], Dz8[d], out int nWorkIdx))
                    continue;
                if (_workVisited[nWorkIdx])
                    continue;

                _workVisited[nWorkIdx] = true;
                MacroCellData nCell = _loadedCells[nWorkIdx >> 8];
                double rawN = nCell.RawBedElevMeters[nWorkIdx & 255].ToDisplayDouble();
                double minNext = curFilled + PriorityFloodEpsilonMeters;
                if (rawN <= minNext)
                {
                    _workFilledElevMeters[nWorkIdx] = minNext;
                    _workLakeSurfaceElevMeters[nWorkIdx] = Math.Max(rawN, curLakeSurface);
                }
                else
                {
                    _workFilledElevMeters[nWorkIdx] = rawN;
                    _workLakeSurfaceElevMeters[nWorkIdx] = rawN;
                }
                HeapPush(nWorkIdx, _workFilledElevMeters[nWorkIdx], _workCanonicalKey[nWorkIdx]);
            }
        }
    }

    private void ComputeLoadedD8AndReverseGraph()
    {
        int totalSubs = _loadedCells.Count * SubCellsPerMacroCell;
        for (int i = 0; i < totalSubs; i++)
        {
            _workReverseHead[i] = -1;
            _workReverseNext[i] = -1;
            _workDownstreamIdx[i] = -1;
        }

        for (int c = 0; c < _loadedCells.Count; c++)
        {
            MacroCellData cell = _loadedCells[c];
            int baseWork = c * SubCellsPerMacroCell;
            for (int lz = 0; lz < SubCellsPerMacroAxis; lz++)
            {
                for (int lx = 0; lx < SubCellsPerMacroAxis; lx++)
                {
                    if (IsWorldDomainBoundary(cell, lx, lz))
                        continue;

                    int workIdx = baseWork + (lz << 4) + lx;
                    double centerElev = _workFilledElevMeters[workIdx];
                    int bestDn = -1;
                    double bestSlope = 0.0;

                    for (int d = 0; d < 8; d++)
                    {
                        if (!TryStepWorkNeighbor(cell, lx, lz, Dx8[d], Dz8[d], out int nWorkIdx))
                            continue;
                        double drop = centerElev - _workFilledElevMeters[nWorkIdx];
                        if (drop <= 0.0)
                            continue;
                        double slope = drop / Dist8Meters[d];
                        if (slope > bestSlope
                            || (slope == bestSlope && bestDn >= 0 && _workCanonicalKey[nWorkIdx] < _workCanonicalKey[bestDn]))
                        {
                            bestSlope = slope;
                            bestDn = nWorkIdx;
                        }
                    }

                    _workDownstreamIdx[workIdx] = bestDn;
                    if (bestDn >= 0)
                    {
                        _workReverseNext[workIdx] = _workReverseHead[bestDn];
                        _workReverseHead[bestDn] = workIdx;
                    }
                }
            }
        }
    }

    private List<(int CellX, int CellZ)> ExpandUpstreamAndFindBorderNeighbors(ref int reusedCarvedSubCells)
    {
        var cellsToLoad = new List<(int CellX, int CellZ)>();
        var seenCells = new HashSet<(int CellX, int CellZ)>();

        while (_bfsQueue.Count > 0)
        {
            int curWork = _bfsQueue.Dequeue();
            MacroCellData cell = _loadedCells[curWork >> 8];
            int localIdx = curWork & 255;
            int lx = localIdx & 15;
            int lz = localIdx >> 4;
            (int sx, int sz) = LocalIdxToWorldSub(cell, localIdx);

            // 1) Any active contributing sub-cell touching an Undiscovered neighbor loads TopographyOnly on that cell.
            for (int d = 0; d < 8; d++)
            {
                int nx = sx + Dx8[d];
                int nz = sz + Dz8[d];
                int nCellX = SubToMacroCoord(nx);
                int nCellZ = SubToMacroCoord(nz);
                if (Bounds is { } b && !b.ContainsCell(nCellX, nCellZ))
                    continue;

                if (!_cells.ContainsKey((nCellX, nCellZ)) && seenCells.Add((nCellX, nCellZ)))
                    cellsToLoad.Add((nCellX, nCellZ));
            }

            // 2) Walk reverse-D8 upstream edges inside the currently loaded region.
            for (int up = _workReverseHead[curWork]; up >= 0; up = _workReverseNext[up])
            {
                MacroCellData upCell = _loadedCells[up >> 8];
                if (upCell.IsCarved[up & 255])
                {
                    reusedCarvedSubCells++;
                    continue;
                }

                if (!_workContributing[up])
                {
                    _workContributing[up] = true;
                    _bfsQueue.Enqueue(up);
                }
            }

            // 3) Cross-border fill-and-spill lake closure check.
            double curFilled = _workFilledElevMeters[curWork];
            for (int d = 0; d < 8; d++)
            {
                if (!TryStepWorkNeighbor(cell, lx, lz, Dx8[d], Dz8[d], out int nWorkIdx))
                    continue;
                if (_workContributing[nWorkIdx])
                    continue;

                MacroCellData nCell = _loadedCells[nWorkIdx >> 8];
                double rawN = nCell.RawBedElevMeters[nWorkIdx & 255].ToDisplayDouble();
                if (rawN < curFilled && curFilled - rawN <= LakeProbeMaxDepthMeters)
                    CheckPotentialBorderLakeLeak(nWorkIdx, curFilled, cellsToLoad, seenCells);
            }
        }

        if (cellsToLoad.Count > 1)
            cellsToLoad.Sort(static (a, b) => a.CellZ != b.CellZ ? a.CellZ.CompareTo(b.CellZ) : a.CellX.CompareTo(b.CellX));

        return cellsToLoad;
    }

    private void CheckPotentialBorderLakeLeak(
        int startWorkIdx,
        double spillwayElevMeters,
        List<(int CellX, int CellZ)> cellsToLoad,
        HashSet<(int CellX, int CellZ)> seenCells)
    {
        int curWork = startWorkIdx;
        int steps = 0;
        int unfloodedSteps = 0;
        while (steps++ < LakeProbeMaxSteps)
        {
            MacroCellData cell = _loadedCells[curWork >> 8];
            int localIdx = curWork & 255;
            int lx = localIdx & 15;
            int lz = localIdx >> 4;
            (int sx, int sz) = LocalIdxToWorldSub(cell, localIdx);
            double curRaw = cell.RawBedElevMeters[localIdx].ToDisplayDouble();
            bool hitUnloaded = false;
            for (int d = 0; d < 8; d++)
            {
                int nx = sx + Dx8[d];
                int nz = sz + Dz8[d];
                int nCellX = SubToMacroCoord(nx);
                int nCellZ = SubToMacroCoord(nz);
                if (Bounds is { } b && !b.ContainsCell(nCellX, nCellZ))
                    continue;

                if (!_cells.ContainsKey((nCellX, nCellZ)))
                {
                    hitUnloaded = true;
                    if (spillwayElevMeters - curRaw <= LakeProbeMaxDepthMeters && seenCells.Add((nCellX, nCellZ)))
                        cellsToLoad.Add((nCellX, nCellZ));
                }
            }
            if (hitUnloaded)
                return;

            double curFilled = _workFilledElevMeters[curWork];
            bool inFloodedDepression = curFilled - curRaw > 0.01;
            if (!inFloodedDepression && ++unfloodedSteps > LakeProbeMaxUnfloodedSteps)
                return;

            int dnWork = _workDownstreamIdx[curWork];
            if (dnWork < 0 || dnWork == curWork)
                return;

            MacroCellData dnCell = _loadedCells[dnWork >> 8];
            double dnRaw = dnCell.RawBedElevMeters[dnWork & 255].ToDisplayDouble();
            if (spillwayElevMeters - dnRaw > LakeProbeMaxDepthMeters)
                return;
            curWork = dnWork;
        }
    }

    private bool IsWorldDomainBoundary(MacroCellData cell, int lx, int lz)
    {
        if (Bounds is not { } b)
            return false;

        int sx = MacroToSub0(cell.CellX) + lx;
        int sz = MacroToSub0(cell.CellZ) + lz;
        int minSubX = MacroToSub0(b.MinCellX);
        int maxSubX = MacroToSub0(b.MaxCellX + 1) - 1;
        int minSubZ = MacroToSub0(b.MinCellZ);
        int maxSubZ = MacroToSub0(b.MaxCellZ + 1) - 1;
        return sx == minSubX || sx == maxSubX || sz == minSubZ || sz == maxSubZ;
    }

    private static bool TryStepWorkNeighbor(
        MacroCellData cell,
        int lx,
        int lz,
        int dx,
        int dz,
        out int neighborWorkIdx)
    {
        int nlx = lx + dx;
        int nlz = lz + dz;
        int dcx = nlx < 0 ? -1 : (nlx >= SubCellsPerMacroAxis ? 1 : 0);
        int dcz = nlz < 0 ? -1 : (nlz >= SubCellsPerMacroAxis ? 1 : 0);

        MacroCellData? nbCell = cell.WaveNeighbors[(dcz + 1) * 3 + (dcx + 1)];
        if (nbCell is null)
        {
            neighborWorkIdx = -1;
            return false;
        }

        neighborWorkIdx = nbCell.WaveCellIndex * SubCellsPerMacroCell + ((nlz & 15) << 4) + (nlx & 15);
        return true;
    }

    private bool TryGetLoadedSubCell(
        int worldSubX,
        int worldSubZ,
        out MacroCellData? cell,
        out int localIdx)
    {
        int cx = SubToMacroCoord(worldSubX);
        int cz = SubToMacroCoord(worldSubZ);
        if (!_cells.TryGetValue((cx, cz), out cell))
        {
            localIdx = -1;
            return false;
        }

        int lx = worldSubX - MacroToSub0(cx);
        int lz = worldSubZ - MacroToSub0(cz);
        localIdx = (lz << 4) + lx;
        return true;
    }

    private static (int SubX, int SubZ) LocalIdxToWorldSub(MacroCellData cell, int localIdx)
        => (MacroToSub0(cell.CellX) + (localIdx & 15), MacroToSub0(cell.CellZ) + (localIdx >> 4));

    private (int SubX, int SubZ) WorkIdxToWorldSub(int workIdx)
    {
        MacroCellData cell = _loadedCells[workIdx >> 8];
        return LocalIdxToWorldSub(cell, workIdx & 255);
    }

    /// <summary>
    /// Bijective signed-lexicographical packing of global <c>(worldSubZ, worldSubX)</c> into a
    /// signed <c>long</c> so Priority-Flood heaps, D8 ties, and topological sorts are strictly
    /// discovery-order invariant across positive and negative coordinates.
    /// </summary>
    private static long PackCanonicalSubKey(int worldSubX, int worldSubZ)
        => ((long)worldSubZ << 32) | (uint)(worldSubX ^ int.MinValue);

    private static bool IsHeapBefore(double keyA, long tieA, double keyB, long tieB)
        => keyA < keyB || (keyA == keyB && tieA < tieB);

    private float ResolveAppliedCarveYears()
    {
        for (int i = 0; i < _loadedCells.Count; i++)
        {
            if (_loadedCells[i].State == MacroCellState.HydrologyCarved)
                return _geologicCarveTotalYears;
        }
        return 0f;
    }

    private MacroWatershedStats ComputeStats(
        int newlyTopoCells,
        int newlyCarvedCells,
        int newlyCarvedSubCells,
        int reusedCarvedSubCells,
        DischargeM3PerSec targetMaxDischarge,
        double discoveryMs,
        float geologicCarveYearsApplied)
    {
        int topoOnly = 0;
        int carved = 0;
        for (int i = 0; i < _loadedCells.Count; i++)
        {
            if (_loadedCells[i].State == MacroCellState.TopographyOnly)
                topoOnly++;
            else if (_loadedCells[i].State == MacroCellState.HydrologyCarved)
                carved++;
        }

        return new MacroWatershedStats(
            _loadedCells.Count,
            topoOnly,
            carved,
            newlyTopoCells,
            newlyCarvedCells,
            newlyCarvedSubCells,
            reusedCarvedSubCells,
            targetMaxDischarge,
            (float)discoveryMs,
            geologicCarveYearsApplied);
    }

    private void HeapPush(int index, double key, long tieKey)
    {
        if (_heapCount == _heapIndices.Length)
        {
            int newCap = _heapIndices.Length * 2;
            Array.Resize(ref _heapIndices, newCap);
            Array.Resize(ref _heapKeys, newCap);
            Array.Resize(ref _heapTies, newCap);
        }

        int pos = _heapCount++;
        while (pos > 0)
        {
            int parent = (pos - 1) >> 1;
            if (!IsHeapBefore(key, tieKey, _heapKeys[parent], _heapTies[parent]))
                break;
            _heapIndices[pos] = _heapIndices[parent];
            _heapKeys[pos] = _heapKeys[parent];
            _heapTies[pos] = _heapTies[parent];
            pos = parent;
        }
        _heapIndices[pos] = index;
        _heapKeys[pos] = key;
        _heapTies[pos] = tieKey;
    }

    private void HeapPop(out int index, out double key)
    {
        index = _heapIndices[0];
        key = _heapKeys[0];
        _heapCount--;
        if (_heapCount == 0)
            return;

        int lastIdx = _heapIndices[_heapCount];
        double lastKey = _heapKeys[_heapCount];
        long lastTie = _heapTies[_heapCount];
        int pos = 0;
        int half = _heapCount >> 1;
        while (pos < half)
        {
            int left = (pos << 1) + 1;
            int right = left + 1;
            int smallest = (right < _heapCount && IsHeapBefore(_heapKeys[right], _heapTies[right], _heapKeys[left], _heapTies[left]))
                ? right
                : left;
            if (!IsHeapBefore(_heapKeys[smallest], _heapTies[smallest], lastKey, lastTie))
                break;
            _heapIndices[pos] = _heapIndices[smallest];
            _heapKeys[pos] = _heapKeys[smallest];
            _heapTies[pos] = _heapTies[smallest];
            pos = smallest;
        }
        _heapIndices[pos] = lastIdx;
        _heapKeys[pos] = lastKey;
        _heapTies[pos] = lastTie;
    }
}
