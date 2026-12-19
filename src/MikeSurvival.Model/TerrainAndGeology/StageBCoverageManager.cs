using System;
using System.Collections.Generic;
using System.Runtime.CompilerServices;
using System.Threading;

namespace MikeSurvival.Model;

/// <summary>
/// Manages canonical Stage B 54 m terrain page solves, resident cache, bilinear sampling,
/// and background 3×3 L7 neighborhood preparation. The complete mapped drainage determines
/// each geological history identically regardless of observer discovery order.
/// Only newly committed storage pages invoke <see cref="SubBasinCommitted"/>.
/// </summary>
public sealed class StageBCoverageManager : IDisposable
{
    // A synchronous observer can sample every published corner, but must release its
    // own lock before a missing page starts or joins a complete watershed solve.
    [ThreadStatic] private static StageBCoverageManager? _publishedReader;

    internal readonly struct PublishedRead : IDisposable
    {
        private readonly StageBCoverageManager? _outer;

        internal PublishedRead(StageBCoverageManager stage)
        {
            _outer = _publishedReader;
            _publishedReader = stage;
        }

        public void Dispose() => _publishedReader = _outer;
    }

    internal sealed class PageRequiredException : Exception
    {
        internal readonly long X, Z;
        internal PageRequiredException(long x, long z) { X = x; Z = z; }
    }

    // A virtual clock per world sector, maintained only by the terrain worker.
    internal sealed class SectorSchedule
    {
        internal sealed class Slot
        {
            private const long CenterServiceWeight = 8L;
            public readonly long X, Z;
            public long Service;
            public bool Center;
            public UnifiedWatershedPartitionResult? Survey;
            internal Slot(long x, long z, long service) { X = x; Z = z; Service = service; }
            // Service tracks virtual weighted time so minimum-Service selection gives the center sector 8x weight (design/stage-b-scheduling.md).
            internal void Charge(long elapsed) => Service += Math.Max(1L, Center ? elapsed : CenterServiceWeight * elapsed);
        }

        internal readonly List<Slot> Slots = new(9);

        internal void Move(long x, long z)
        {
            Slots.RemoveAll(s => Math.Abs(s.X - x) > 1 || Math.Abs(s.Z - z) > 1);
            long minimum = Slots.Count == 0 ? 0 : long.MaxValue;
            foreach (var s in Slots) minimum = Math.Min(minimum, s.Service);
            for (long j = z - 1; j <= z + 1; ++j)
            for (long i = x - 1; i <= x + 1; ++i)
            {
                var slot = Slots.Find(s => s.X == i && s.Z == j);
                if (slot == null) Slots.Add(slot = new Slot(i, j, minimum));
                slot.Center = i == x && j == z;
            }
        }

        internal Slot? Next(long x, long z, Predicate<Slot> ready)
        {
            Slot? selected = null;
            long bestDistance = long.MaxValue;
            foreach (var s in Slots)
            {
                if (!ready(s)) continue;
                long dx = x - s.X * WorldGrid.L3PerL7Axis, dz = z - s.Z * WorldGrid.L3PerL7Axis;
                long distance = dx * dx + dz * dz;
                if (selected == null || s.Service < selected.Service ||
                    (s.Service == selected.Service && (distance < bestDistance ||
                    (distance == bestDistance && (s.Z < selected.Z || (s.Z == selected.Z && s.X < selected.X))))))
                {
                    selected = s;
                    bestDistance = distance;
                }
            }
            return selected;
        }
    }

    public const int DefaultMaxCachedSubBasins = 64;
    public const int DefaultMaxCachedL3Containers = 131_072;
    /// <summary>[D] Maximum decoded hot L3 pages kept materialized in managed RAM (design/stage-b-scheduling.md).</summary>
    public const int MaxDecodedL3Pages = 4096;

    private static readonly Fraction F0_5 = Fraction.Of(0.5);

    private readonly VoronoiRockiesTerrain _voronoi;
    private readonly StageBPageCache _cache;
    private readonly StageBTerrainSampler _sampler;
    private readonly StageBNeighborhoodScheduler _scheduler;

    [ThreadStatic]
    private static int _postCommitDepth;

    private int _disposed;
    private readonly object _statusLock = new();
    private StageBCoverageStatus _latestStatus;
    private int _l7ExpansionAtSteadyState;

    /// <summary>
    /// Fired when a Stage B sub-basin is newly solved and its owned 54 m pages are committed to the public cache.
    /// </summary>
    public event Action<UnifiedSubBasinDescriptor>? SubBasinCommitted;

    /// <summary>
    /// Fired when the neighborhood scheduler discovers an already-resident sub-basin entering the active 3×3 L7
    /// neighborhood window. Unlike <see cref="SubBasinCommitted"/>, no new geological solve occurred.
    /// </summary>
    public event Action<UnifiedSubBasinDescriptor>? ResidentNeighborhoodBasinEntered;

    public int CachedSubBasinCount => _cache.CachedSubBasinCount;
    /// <summary>
    /// Count of published public 54 m L3 page index entries currently mapped in the public cache
    /// (distinct from total mapped interior pages including private upstream contributors and from the bounded decoded hot-page LRU).
    /// </summary>
    public int CachedL3ContainerCount => _cache.CachedL3ContainerCount;
    public int MaxCachedSubBasins => _cache.MaxCachedSubBasins;
    public int MaxCachedL3Containers => _cache.MaxCachedL3Containers;
    public bool HasGpuCompute => _cache.HasGpuCompute;
    public string ActiveBackendName => _cache.ActiveBackendName;

    public UnifiedSubBasinId CurrentTerrainJob => _cache.CurrentTerrainJob;
    public long TerrainSolvesStarted => _cache.TerrainSolvesStarted;
    public long TerrainSolvesCompleted => _cache.TerrainSolvesCompleted;
    public int OutstandingNeighborhoodBasins => _scheduler.OutstandingNeighborhoodBasins;
    public int UndiscoveredSectorCount => _scheduler.UndiscoveredSectorCount;
    public int DeviceBlockedBasins => _scheduler.DeviceBlockedBasins;
    public int PreparedSectorCount => _scheduler.PreparedSectorCount;
    public int InterruptedBackgroundSolves => _scheduler.InterruptedBackgroundSolves;
    public int DeferredBackgroundSolves => _scheduler.DeferredBackgroundSolves;

    /// <summary>Number of pending background L7 requests (0 or 1).</summary>
    public int PendingQueueCount => _scheduler.PendingQueueCount;

    /// <summary>True while the dedicated StageB-L7 background worker is actively executing a turn.</summary>
    public bool IsBackgroundWorkerRunning => _scheduler.IsBackgroundWorkerRunning;

    /// <summary>All watersheds covering the requested fixed L7 core have been solved.</summary>
    public bool IsL7ExpansionAtSteadyState => Volatile.Read(ref _l7ExpansionAtSteadyState) != 0;

    /// <summary>Most recently computed L7 coverage status snapshot.</summary>
    public StageBCoverageStatus LatestStatus
    {
        get
        {
            lock (_statusLock)
                return _latestStatus;
        }
    }

    internal static bool OwnsPublicPage(UnifiedSubBasinDescriptor owner, long x, long z)
        => WorldGrid.ParentCoord(x, WorldGrid.LevelsL7ToL3) == WorldGrid.ParentCoord(owner.PourPointL3Ix, WorldGrid.LevelsL7ToL3)
        && WorldGrid.ParentCoord(z, WorldGrid.LevelsL7ToL3) == WorldGrid.ParentCoord(owner.PourPointL3Iz, WorldGrid.LevelsL7ToL3);

    internal StageBCoverageManager(
        VoronoiRockiesTerrain voronoi,
        RockiesGeologyField geology,
        Meter valleyDatumAslMeters,
        int maxCachedSubBasins = DefaultMaxCachedSubBasins,
        int maxCachedL3Containers = DefaultMaxCachedL3Containers)
    {
        _voronoi = voronoi ?? throw new ArgumentNullException(nameof(voronoi));
        if (geology is null) throw new ArgumentNullException(nameof(geology));

        StageBNeighborhoodScheduler? scheduler = null;
        _cache = new StageBPageCache(
            _voronoi,
            geology,
            valleyDatumAslMeters,
            Math.Max(1, maxCachedSubBasins),
            Math.Max(256, maxCachedL3Containers),
            isDisposed: () => Volatile.Read(ref _disposed) != 0,
            isInNeighborhood: basin => scheduler?.InNeighborhood(basin) == true,
            isSurveyPinnedBySchedule: partition => scheduler?.IsSurveyPinned(partition) == true,
            beginUrgent: id => scheduler?.BeginUrgent(id),
            endUrgent: id => scheduler?.EndUrgent(id),
            onSubBasinCommitted: NotifySubBasinCommitted);

        _sampler = new StageBTerrainSampler(this, _cache, valleyDatumAslMeters);
        _scheduler = scheduler = new StageBNeighborhoodScheduler(
            this,
            _cache,
            isDisposed: () => Volatile.Read(ref _disposed) != 0,
            onResidentBasinEntered: d => ResidentNeighborhoodBasinEntered?.Invoke(d));
    }

    /// <summary>Attaches or detaches the GPU Stage B compute backend (solving without an attached backend throws <see cref="InvalidOperationException"/>).</summary>
    public void AttachGpuCompute(IStageBSubBasinCompute? compute) => _cache.AttachGpuCompute(compute);

    /// <summary>Non-blocking O(1) check whether Stage B sub-basin <paramref name="id"/> is currently solved and resident.</summary>
    public bool IsSubBasinSolved(UnifiedSubBasinId id) => _cache.IsSubBasinSolved(id);

    /// <summary>Read an owned core page without starting a geological solve.</summary>
    public bool TryGetL3Container(long l3x, long l3z, out StageBL3Container? container)
    {
        if (_cache.TryReadPage((l3x, l3z), out var page))
        {
            container = page;
            return true;
        }
        container = null;
        return false;
    }

    /// <summary>Non-blocking O(1) lookup of exact carved Stage B surface elevation and regolith at a global L0 (2 m) cell.</summary>
    [MethodImpl(MethodImplOptions.AggressiveInlining)]
    public bool TrySampleCarved2mCell(long globalL0X, long globalL0Z, out Meter surfLocalM, out Meter regolithM)
        => _cache.TrySampleCarved2mCell(globalL0X, globalL0Z, out surfLocalM, out regolithM);

    /// <summary>
    /// Non-blocking diagnostic lookup for an already-solved Stage B sub-basin. Reconstructs a transient
    /// <see cref="StageBSubBasinOutput"/> on demand from resident paged <see cref="StageBL3Container"/>s
    /// without retaining rectangular sub-basin buffers in cache.
    /// </summary>
    public bool TryGetSolvedSubBasin(UnifiedSubBasinId id, out StageBSubBasinOutput? output)
        => _cache.TryGetSolvedSubBasin(id, out output);

    /// <summary>Canonical watersheds in scheduling order. Each already includes its contributors.</summary>
    public UnifiedWatershedPartitionResult GetL7SubBasins(
        Meter xMeters,
        Meter zMeters,
        out List<UnifiedSubBasinDescriptor> orderedL7SubBasins,
        out UnifiedSubBasinDescriptor activeSubBasin)
    {
        _voronoi.EnsureL8CoverageAround(xMeters, zMeters);
        return BuildL7PartitionAndPriorityOrder(xMeters, zMeters, out orderedL7SubBasins, out activeSubBasin);
    }

    /// <summary>Solve the complete drainage at the requested point directly in the foreground.</summary>
    public StageBCoverageStatus EnsureActiveSubBasinAround(Meter xMeters, Meter zMeters)
    {
        if (Volatile.Read(ref _disposed) != 0)
            return LatestStatus;

        _voronoi.EnsureL8CoverageAround(xMeters, zMeters);
        UnifiedWatershedPartitionResult partition = BuildL7PartitionAndPriorityOrder(
            xMeters, zMeters,
            out List<UnifiedSubBasinDescriptor> orderedL7,
            out UnifiedSubBasinDescriptor activeBasin);

        _cache.ProtectSector(partition);
        int solvedThisCall = 0;
        if (_cache.Publish(partition, activeBasin, out bool changed) != null && changed)
            solvedThisCall = 1;
        _cache.TrimCacheIfNeeded(activeBasin.Id);

        return RecordStatus(orderedL7, activeBasin, solvedThisCall);
    }

    /// <summary>Solve all watersheds in the fixed L7 sector directly in the foreground, starting with the requested one.</summary>
    public StageBCoverageStatus EnsureL7CoverageAround(
        Meter xMeters,
        Meter zMeters,
        Action<int, int>? progressCallback = null)
    {
        if (Volatile.Read(ref _disposed) != 0)
            return LatestStatus;

        _scheduler.ClearPendingL7Slot();
        return ExecuteL7Coverage(
            xMeters, zMeters,
            maxSubBasinsPerCall: int.MaxValue,
            checkCancel: false,
            cancelGeneration: 0,
            progressCallback: progressCallback);
    }

    /// <summary>Advance bounded coverage of the fixed L7 sector containing the requested point directly in the foreground.</summary>
    public StageBCoverageStatus StepLazyL7Expansion(
        Meter xMeters,
        Meter zMeters,
        int maxSubBasinsPerCall = 1)
    {
        if (Volatile.Read(ref _disposed) != 0)
            return LatestStatus;

        return ExecuteL7Coverage(
            xMeters, zMeters,
            maxSubBasinsPerCall: maxSubBasinsPerCall,
            checkCancel: false,
            cancelGeneration: 0,
            progressCallback: null);
    }

    /// <summary>Non-blocking fire-and-forget enqueue of a single-slot L7 background coverage request.</summary>
    public void EnqueueL7CoverageAround(Meter xMeters, Meter zMeters)
        => _scheduler.EnqueueL7CoverageAround(xMeters, zMeters);

    /// <summary>Set the latest play focus. The worker continues without a stream of frame requests.</summary>
    public void QueueNeighborhoodCoverage(Meter xMeters, Meter zMeters)
        => _scheduler.QueueNeighborhoodCoverage(xMeters, zMeters);

    public void ThrowIfBackgroundFaulted() => _scheduler.ThrowIfBackgroundFaulted();

    /// <summary>
    /// Drops pending background coverage requests, signals the background worker to stop between
    /// sub-basins via a monotonic cancel generation, and waits cleanly for active background work to become idle.
    /// </summary>
    public void DrainAndCancelBackgroundQueue() => _scheduler.DrainAndCancelBackgroundQueue();

    /// <summary>Cancels and drains the background coverage worker permanently for clean shutdown.</summary>
    public void Dispose()
    {
        Volatile.Write(ref _disposed, 1);
        bool joined = _scheduler.StopAndJoinOnDispose();
        _cache.ClearOnDispose(joined);
    }

    /// <summary>
    /// O(1) lookup or on-demand solve of the paged L3 (54 m) Stage B container at (<paramref name="l3x"/>, <paramref name="l3z"/>).
    /// Inside a <see cref="PublishedRead"/> scope on the calling thread, throws <see cref="PageRequiredException"/>
    /// instead of starting or joining a watershed solve when the page is not yet published.
    /// </summary>
    public StageBL3Container GetOrSolveL3Container(long l3x, long l3z)
        => _cache.GetOrSolveL3Container(l3x, l3z, rejectMissingForPublishedReader: ReferenceEquals(_publishedReader, this));

    /// <summary>
    /// Diagnostic helper returning a transient <see cref="StageBSubBasinOutput"/> for the sub-basin owning
    /// (<paramref name="xMeters"/>, <paramref name="zMeters"/>).
    /// </summary>
    public StageBSubBasinOutput GetOrSolveBasinAt(Meter xMeters, Meter zMeters)
        => _cache.GetOrSolveBasinAtL3(
            WorldGrid.WorldToCoordLong(WorldGridLevel.L3, xMeters),
            WorldGrid.WorldToCoordLong(WorldGridLevel.L3, zMeters));

    /// <summary>
    /// Diagnostic helper returning a transient <see cref="StageBSubBasinOutput"/> for the sub-basin owning L3 cell
    /// (<paramref name="l3x"/>, <paramref name="l3z"/>).
    /// </summary>
    public StageBSubBasinOutput GetOrSolveBasinAtL3(long l3x, long l3z)
        => _cache.GetOrSolveBasinAtL3(l3x, l3z);

    public StageBSubBasinOutput GetWatershedSurface(UnifiedSubBasinDescriptor domain)
        => _cache.GetWatershedSurface(domain);

    /// <summary>One observer-independent flow survey for the L7 sector owning this 54 m cell.</summary>
    public UnifiedWatershedPartitionResult GetCanonicalSurvey(long l3x, long l3z)
        => _cache.GetCanonicalSurvey(l3x, l3z);

    /// <summary>
    /// Bilinear local elevation sample above valley datum over committed 54 m Stage B pages.
    /// Inside a <see cref="PublishedRead"/> scope on the calling thread, throws <see cref="PageRequiredException"/>
    /// if any required corner page is not yet published.
    /// </summary>
    [MethodImpl(MethodImplOptions.AggressiveInlining)]
    public Meter SampleElevationLocalMeters(Meter xMeters, Meter zMeters)
        => _sampler.SampleElevationLocalMeters(xMeters, zMeters);

    public void SampleGeologyState(
        Meter xMeters,
        Meter zMeters,
        out Meter regolithDepthMeters,
        out Meter bedrockElevLocalMeters,
        out Meter baseGrainD50Meters,
        out Fraction bedrockErodibilityFactor,
        out Fraction fractureWeaknessFrac)
        => _sampler.SampleGeologyState(
            xMeters, zMeters,
            out regolithDepthMeters,
            out bedrockElevLocalMeters,
            out baseGrainD50Meters,
            out bedrockErodibilityFactor,
            out fractureWeaknessFrac);

    /// <summary>
    /// Bilinear elevation, carve, and optional geology sample over committed 54 m Stage B pages.
    /// Inside a <see cref="PublishedRead"/> scope on the calling thread, throws <see cref="PageRequiredException"/>
    /// if any required corner page is not yet published.
    /// </summary>
    public LocalFluvialSample SampleAt(Meter xMeters, Meter zMeters, bool includeGeology)
        => _sampler.SampleAt(xMeters, zMeters, includeGeology);

    /// <summary>
    /// Non-solving read-only Stage B sample for already-committed L3 cells. Returns false if any required
    /// corner page has not been solved yet, and never triggers nested Stage B solves across sub-basin borders.
    /// </summary>
    public bool TrySampleSolvedAt(
        Meter xMeters,
        Meter zMeters,
        bool includeGeology,
        out LocalFluvialSample sample)
        => _sampler.TrySampleSolvedAt(xMeters, zMeters, includeGeology, out sample);

    internal void ExecuteBackgroundL7Step(Meter xMeters, Meter zMeters, int cancelGeneration)
    {
        ExecuteL7Coverage(
            xMeters, zMeters,
            maxSubBasinsPerCall: 1,
            checkCancel: true,
            cancelGeneration: cancelGeneration,
            progressCallback: null);
    }

    private StageBCoverageStatus ExecuteL7Coverage(
        Meter xMeters,
        Meter zMeters,
        int maxSubBasinsPerCall,
        bool checkCancel,
        int cancelGeneration,
        Action<int, int>? progressCallback)
    {
        _voronoi.EnsureL8CoverageAround(xMeters, zMeters);

        UnifiedWatershedPartitionResult partition = BuildL7PartitionAndPriorityOrder(
            xMeters,
            zMeters,
            out List<UnifiedSubBasinDescriptor> orderedL7,
            out UnifiedSubBasinDescriptor activeBasin);

        int targetCount = orderedL7.Count;
        _cache.ProtectSector(partition);
        int solvedThisCall = 0;
        if (maxSubBasinsPerCall > 0)
        {
            int alreadySolvedCount = 0;
            if (progressCallback is not null)
            {
                for (int i = 0; i < targetCount; i++)
                {
                    if (_cache.IsSubBasinSolved(orderedL7[i].Id))
                        alreadySolvedCount++;
                }
                progressCallback(alreadySolvedCount, targetCount);
            }

            Func<StageBBackgroundMode>? bgMode = checkCancel
                ? () => _scheduler.IsGenerationCancelled(cancelGeneration)
                    ? StageBBackgroundMode.Cancel
                    : StageBBackgroundMode.ContinueBackground
                : null;

            for (int i = 0; i < targetCount && solvedThisCall < maxSubBasinsPerCall; i++)
            {
                if (checkCancel && _scheduler.IsGenerationCancelled(cancelGeneration))
                    break;
                if (_cache.Publish(partition, orderedL7[i], out bool changed, bgMode) != null && changed)
                {
                    solvedThisCall++;
                    progressCallback?.Invoke(alreadySolvedCount + solvedThisCall, targetCount);
                }
            }
        }
        _cache.TrimCacheIfNeeded(activeBasin.Id);

        return RecordStatus(orderedL7, activeBasin, solvedThisCall);
    }

    private StageBCoverageStatus RecordStatus(
        List<UnifiedSubBasinDescriptor> orderedL7,
        UnifiedSubBasinDescriptor activeBasin,
        int solvedThisCall)
    {
        int solvedL7 = 0;
        for (int i = 0; i < orderedL7.Count; i++)
        {
            if (_cache.IsSubBasinSolved(orderedL7[i].Id))
                solvedL7++;
        }

        var status = new StageBCoverageStatus(
            _cache.IsSubBasinSolved(activeBasin.Id), solvedL7, orderedL7.Count, solvedThisCall);
        Volatile.Write(ref _l7ExpansionAtSteadyState, status.IsL7Complete ? 1 : 0);

        lock (_statusLock)
            _latestStatus = status;

        return status;
    }

    private UnifiedWatershedPartitionResult BuildL7PartitionAndPriorityOrder(
        Meter xMeters,
        Meter zMeters,
        out List<UnifiedSubBasinDescriptor> orderedL7SubBasins,
        out UnifiedSubBasinDescriptor activeSubBasin)
    {
        long x = WorldGrid.WorldToCoordLong(WorldGridLevel.L3, xMeters);
        long z = WorldGrid.WorldToCoordLong(WorldGridLevel.L3, zMeters);
        UnifiedWatershedPartitionResult partition = _cache.GetCanonicalSurvey(x, z);
        if (!partition.TryGetSubBasinAtL3(x, z, out var current) || current is null)
            throw new InvalidOperationException($"No core watershed for ({x},{z}).");
        activeSubBasin = current;
        var order = new List<UnifiedSubBasinDescriptor>(partition.SubBasins);
        order.Sort((a, b) =>
        {
            if (a.Id == b.Id) return 0;
            if (a.Id == current.Id) return -1;
            if (b.Id == current.Id) return 1;
            Fraction da = DistanceSqToBasinCenter(a, xMeters, zMeters);
            Fraction db = DistanceSqToBasinCenter(b, xMeters, zMeters);
            return da == db ? a.Id.CompareTo(b.Id) : da < db ? -1 : 1;
        });
        orderedL7SubBasins = order;
        return partition;
    }

    private void NotifySubBasinCommitted(UnifiedSubBasinDescriptor desc)
    {
        Action<UnifiedSubBasinDescriptor>? handlers = SubBasinCommitted;
        if (handlers is null || _postCommitDepth > 0)
            return;

        _postCommitDepth++;
        try
        {
            handlers.Invoke(desc);
        }
        finally
        {
            _postCommitDepth--;
        }
    }

    [MethodImpl(MethodImplOptions.AggressiveInlining)]
    private static Fraction DistanceSqToBasinCenter(UnifiedSubBasinDescriptor desc, Meter xMeters, Meter zMeters)
    {
        Meter centerX = desc.OriginXMeters + desc.CellSizeMeters * (Fraction.Of(desc.GridWidth) * F0_5);
        Meter centerZ = desc.OriginZMeters + desc.CellSizeMeters * (Fraction.Of(desc.GridHeight) * F0_5);
        Fraction dx = (centerX - xMeters).Meters();
        Fraction dz = (centerZ - zMeters).Meters();
        return dx * dx + dz * dz;
    }
}
