using System;
using System.Collections.Concurrent;
using System.Collections.Generic;
using System.Diagnostics;
using System.Runtime.CompilerServices;
using System.Threading;
using System.Threading.Tasks;

namespace MikeSurvival.Model;

/// <summary>
/// Thread-safe, strictly observer-independent coverage manager for continuous 2 m Stage B landscape evolution.
/// Caches canonical L8-snapped <see cref="UnifiedWatershedPartitionResult"/> partitions, covers the player's
/// L8 (13,122 m) square in upstream-to-downstream topological order (prioritizing the player's active sub-basin
/// and its L8-bounded upstream feeder sub-basins first, stopping cleanly at the L8 edge so trunk rivers entering
/// from beyond L8 retain their conserved Stage A runoff handoff, then remaining L8 sub-basins by distance to the
/// player), solves natural sub-basins as strictly transient GPU/CPU workspaces through a strict FIFO
/// single-consumer queue with automatic flush-batching, immediately unpacks solved L0 (2 m) cells into paged
/// canonical L3 (54 m = 27 x 27) <see cref="StageBL3Container"/> storage (discarding rectangular sub-basin
/// wrappers), fires <see cref="SubBasinCommitted"/> on every newly committed sub-basin so Stages 2, 3, and 4
/// complete together, provides seamless O(1) bilinear sampling across L3 borders, and enforces bounded
/// L3-container LRU eviction.
/// </summary>
public sealed class StageBCoverageManager : IDisposable
{
    public const int DefaultMaxCachedSubBasins = 64;
    public const int DefaultMaxCachedL3Containers = 131_072;
    private const int BatchFlushThreshold = 4;
    private const long ShutdownWaitSeconds = 5L;

    private static readonly Fraction F0 = Fraction.Zero;
    private static readonly Fraction F1 = Fraction.One;
    private static readonly Fraction F0_20 = Fraction.Of(0.20);
    private static readonly Fraction F0_5 = Fraction.Of(0.5);
    private static readonly Fraction F0_55 = Fraction.Of(0.55);
    private static readonly Fraction F1e_6 = Fraction.Of(1.0e-6);
    private static readonly Fraction F1e_12 = Fraction.Of(1.0e-12);
    private static readonly Fraction TwoThirdsFrac = Fraction.Of(2.0 / 3.0);
    private static readonly Meter M0_02 = Meter.Create(0.02);
    private static readonly Meter M0_05 = Meter.Create(0.05);
    private static readonly Meter M0_35 = Meter.Create(0.35);
    private static readonly Meter M4_0 = Meter.Create(4.0);
    private static readonly Meter TwoCellSpanMeters = WorldGrid.L0Meters + WorldGrid.L0Meters;
    private static readonly Meter BoxUpperEpsMeters = Meter.Create(0.5);
    private static readonly Meter SegmentPadMeters = Meter.Create(8.0);
    private static readonly Meter SearchPadMeters = Meter.Create(4.0);

    private enum CoverageRequestKind : byte
    {
        EnqueueL8Coverage = 0,
        EnsureActiveAndFeedersSync = 1,
        EnsureL8Sync = 2,
        StepLazyL8Sync = 3,
    }

    private readonly struct CoverageRequest
    {
        public readonly CoverageRequestKind Kind;
        public readonly Meter XMeters;
        public readonly Meter ZMeters;
        public readonly long L3X;
        public readonly long L3Z;
        public readonly bool IncludeUpstreamFeedersInL8;
        public readonly int MaxLazySubBasins;
        public readonly int CancelGeneration;
        public readonly Action<int, int>? ProgressCallback;
        public readonly TaskCompletionSource<StageBCoverageStatus>? Done;

        public CoverageRequest(
            CoverageRequestKind kind,
            Meter xMeters,
            Meter zMeters,
            long l3x,
            long l3z,
            bool includeUpstreamFeedersInL8,
            int maxLazySubBasins,
            int cancelGeneration,
            TaskCompletionSource<StageBCoverageStatus>? done,
            Action<int, int>? progressCallback = null)
        {
            Kind = kind;
            XMeters = xMeters;
            ZMeters = zMeters;
            L3X = l3x;
            L3Z = l3z;
            IncludeUpstreamFeedersInL8 = includeUpstreamFeedersInL8;
            MaxLazySubBasins = maxLazySubBasins;
            CancelGeneration = cancelGeneration;
            ProgressCallback = progressCallback;
            Done = done;
        }
    }

    private readonly VoronoiRockiesTerrain _voronoi;
    private readonly RockiesGeologyField _geology;
    private readonly Meter _valleyDatumAslMeters;
    private readonly int _maxCachedSubBasins;
    private readonly int _maxCachedL3Containers;

    private volatile IStageBSubBasinCompute? _gpuCompute;

    [ThreadStatic]
    private static int _postCommitDepth;

    /// <summary>
    /// Fired immediately after a newly solved Stage B sub-basin has unpacked all of its L0 (2 m) cells
    /// into resident paged <see cref="StageBL3Container"/>s and published its conserved bankfull outflow.
    /// </summary>
    public event Action<UnifiedSubBasinDescriptor>? SubBasinCommitted;

    // Canonical paged sparse 2D array of solved Stage B L0 (2 m) cells packed into L3 (54 m) containers.
    // Sub-basin workspaces are strictly transient and discarded immediately after unpacking into _l3Containers.
    // _solvedBasinOutflows is permanent (16 B/basin) so downstream sub-basins always retain consistent inflows
    // even if an upstream sub-basin's L3 containers are later evicted from _residentBasins / _l3Containers.
    private readonly ConcurrentDictionary<(long L3x, long L3z), StageBL3Container> _l3Containers = new();
    private readonly ConcurrentDictionary<UnifiedSubBasinId, DischargeM3PerSec> _solvedBasinOutflows = new();
    private readonly ConcurrentDictionary<UnifiedSubBasinId, byte> _residentBasins = new();
    private readonly ConcurrentDictionary<(UnifiedSubBasinId Id, bool ForceResolve), Lazy<(DischargeM3PerSec Outflow, bool NewlyCommitted)>> _inFlightSolves = new();
    private readonly ConcurrentDictionary<(long MinSx, long MaxSx, long MinSz, long MaxSz), Lazy<UnifiedWatershedPartitionResult>> _partitionCache = new();

    private readonly object _evictLock = new();
    private HashSet<UnifiedSubBasinId> _protectedIds = new();

    // Strict FIFO coverage queue drained sequentially by a dedicated StageB-L8 background thread with automatic flush-batching.
    private readonly object _queueLock = new();
    private readonly Queue<CoverageRequest> _solveQueue = new();
    private Thread? _workerThread;
    private bool _workerStarted;
    private bool _drainRunning;
    private bool _hasLastEnqueued;
    private (long L3x, long L3z) _lastEnqueuedL3;
    private bool _lastEnqueuedIncludeFeeders;
    private int _cancelGeneration;
    private int _activeDrainCancelGen;
    private int _disposed;

    // Live coverage telemetry (strictly int / bool / StageBCoverageStatus, zero bare float/double).
    private readonly object _statusLock = new();
    private StageBCoverageStatus _latestStatus;
    private int _solvedUpstreamFeederCount;
    private int _totalUpstreamFeederCount;
    private int _l8ExpansionAtSteadyState;

    public int CachedSubBasinCount => _residentBasins.Count;
    public int CachedL3ContainerCount => _l3Containers.Count;
    public int MaxCachedSubBasins => _maxCachedSubBasins;
    public int MaxCachedL3Containers => _maxCachedL3Containers;
    public bool HasGpuCompute => _gpuCompute is not null;
    public string ActiveBackendName => _gpuCompute?.BackendName ?? "Unattached";

    /// <summary>Current number of pending items waiting in the strict FIFO Stage B coverage queue.</summary>
    public int PendingQueueCount
    {
        get
        {
            lock (_queueLock)
                return _solveQueue.Count;
        }
    }

    /// <summary>True while the single sequential FIFO Stage B coverage consumer is actively draining work.</summary>
    public bool IsBackgroundWorkerRunning
    {
        get
        {
            lock (_queueLock)
                return _drainRunning;
        }
    }

    /// <summary>Number of solved L8-bounded upstream feeder sub-basins feeding the player's active sub-basin.</summary>
    public int SolvedUpstreamFeederCount => Volatile.Read(ref _solvedUpstreamFeederCount);

    /// <summary>Total number of L8-bounded upstream feeder sub-basins feeding the player's active sub-basin.</summary>
    public int TotalUpstreamFeederCount => Volatile.Read(ref _totalUpstreamFeederCount);

    /// <summary>
    /// True once the player's active sub-basin, its L8-bounded upstream feeders, and all sub-basins
    /// covering the snapped L8 sector around the last evaluated position are solved so further
    /// background steps would not solve new basins.
    /// </summary>
    public bool IsL8ExpansionAtSteadyState => Volatile.Read(ref _l8ExpansionAtSteadyState) != 0;

    /// <summary>Most recently computed L8 coverage status snapshot.</summary>
    public StageBCoverageStatus LatestStatus
    {
        get
        {
            lock (_statusLock)
                return _latestStatus;
        }
    }

    internal StageBCoverageManager(
        VoronoiRockiesTerrain voronoi,
        RockiesGeologyField geology,
        Meter valleyDatumAslMeters,
        int maxCachedSubBasins = DefaultMaxCachedSubBasins,
        int maxCachedL3Containers = DefaultMaxCachedL3Containers)
    {
        _voronoi = voronoi ?? throw new ArgumentNullException(nameof(voronoi));
        _geology = geology ?? throw new ArgumentNullException(nameof(geology));
        _valleyDatumAslMeters = valleyDatumAslMeters;
        _maxCachedSubBasins = Math.Max(4, maxCachedSubBasins);
        _maxCachedL3Containers = Math.Max(256, maxCachedL3Containers);
    }

    /// <summary>Attaches or detaches the GPU Stage B compute backend (solving without an attached backend throws <see cref="InvalidOperationException"/>).</summary>
    public void AttachGpuCompute(IStageBSubBasinCompute? compute)
    {
        _gpuCompute = compute;
    }

    /// <summary>Non-blocking O(1) check whether Stage B sub-basin <paramref name="id"/> is currently solved and resident.</summary>
    public bool IsSubBasinSolved(UnifiedSubBasinId id)
        => _residentBasins.ContainsKey(id);

    /// <summary>Non-blocking O(1) lookup of a solved sub-basin's conserved bankfull pour-point outflow.</summary>
    public bool TryGetSolvedSubBasinOutflow(UnifiedSubBasinId id, out DischargeM3PerSec outflow)
        => _solvedBasinOutflows.TryGetValue(id, out outflow);

    /// <summary>Non-blocking O(1) lookup for an already-resident paged L3 (54 m) Stage B container without triggering any solve.</summary>
    [MethodImpl(MethodImplOptions.AggressiveInlining)]
    public bool TryGetL3Container(long l3x, long l3z, out StageBL3Container? container)
    {
        if (_l3Containers.TryGetValue((l3x, l3z), out container))
        {
            TouchAccess(container);
            return true;
        }
        return false;
    }

    /// <summary>Non-blocking O(1) lookup of exact carved Stage B surface elevation and regolith at a global L0 (2 m) cell.</summary>
    [MethodImpl(MethodImplOptions.AggressiveInlining)]
    public bool TrySampleCarved2mCell(long globalL0X, long globalL0Z, out Meter surfLocalM, out Meter regolithM)
    {
        long l3x = WorldGrid.ParentCoord(globalL0X, 3);
        long l3z = WorldGrid.ParentCoord(globalL0Z, 3);
        if (_l3Containers.TryGetValue((l3x, l3z), out StageBL3Container? container))
        {
            TouchAccess(container);
            int lx = WorldGrid.LocalChildIndex(globalL0X, 3);
            int lz = WorldGrid.LocalChildIndex(globalL0Z, 3);
            int idx = lz * StageBL3Container.SideL0 + lx;
            surfLocalM = container.SurfaceElevLocalMeters[idx];
            regolithM = container.RegolithDepthMeters[idx];
            return true;
        }

        surfLocalM = Meter.Zero;
        regolithM = Meter.Zero;
        return false;
    }

    /// <summary>
    /// Non-blocking diagnostic lookup for an already-solved Stage B sub-basin. Reconstructs a transient
    /// <see cref="StageBSubBasinOutput"/> on demand from resident paged <see cref="StageBL3Container"/>s
    /// without retaining rectangular sub-basin buffers in cache.
    /// </summary>
    public bool TryGetSolvedSubBasin(UnifiedSubBasinId id, out StageBSubBasinOutput? output)
    {
        if (_solvedBasinOutflows.TryGetValue(id, out DischargeM3PerSec outflow))
        {
            foreach (Lazy<UnifiedWatershedPartitionResult> lazyPart in _partitionCache.Values)
            {
                if (!lazyPart.IsValueCreated)
                    continue;
                if (lazyPart.Value.TryGetSubBasin(id, out UnifiedSubBasinDescriptor? desc) && desc is not null)
                    return TryReconstructTransientSubBasinOutput(desc, outflow, out output);
            }
        }
        output = null;
        return false;
    }

    /// <summary>
    /// Returns the canonical L8-snapped watershed partition and topologically ordered L8 sub-basins
    /// around (<paramref name="xMeters"/>, <paramref name="zMeters"/>): the player's active sub-basin
    /// and its L8-bounded upstream feeders first, followed by all remaining L8 sub-basins in
    /// closest-first upstream-to-downstream topological order.
    /// </summary>
    public UnifiedWatershedPartitionResult GetL8SubBasins(
        Meter xMeters,
        Meter zMeters,
        out List<UnifiedSubBasinDescriptor> orderedL8SubBasins,
        out UnifiedSubBasinDescriptor activeSubBasin,
        out HashSet<UnifiedSubBasinId> upstreamFeederIds,
        bool includeUpstreamFeedersInL8 = true)
    {
        _voronoi.EnsureL8CoverageAround(xMeters, zMeters);
        UnifiedWatershedPartitionResult partition = BuildL8PartitionAndPriorityOrder(
            xMeters, zMeters, includeUpstreamFeedersInL8,
            out orderedL8SubBasins, out activeSubBasin, out _, out upstreamFeederIds);
        return partition;
    }

    /// <summary>
    /// Ensures Stage A (L8 Voronoi sectors), the player's active Stage B sub-basin, and all L8-bounded
    /// upstream feeder sub-basins feeding it are solved in upstream-to-downstream topological order.
    /// Serializes cleanly through the strict FIFO coverage queue.
    /// </summary>
    public StageBCoverageStatus EnsureActiveSubBasinAndFeedersAround(
        Meter xMeters,
        Meter zMeters,
        bool includeUpstreamFeedersInL8 = true)
    {
        if (Volatile.Read(ref _disposed) != 0)
            return LatestStatus;

        long l3x = WorldGrid.WorldToCoordLong(WorldGridLevel.L3, xMeters);
        long l3z = WorldGrid.WorldToCoordLong(WorldGridLevel.L3, zMeters);
        var tcs = new TaskCompletionSource<StageBCoverageStatus>(TaskCreationOptions.RunContinuationsAsynchronously);

        bool runHere;
        int reqCancelGen;
        lock (_queueLock)
        {
            if (Volatile.Read(ref _disposed) != 0)
                return LatestStatus;

            reqCancelGen = Volatile.Read(ref _cancelGeneration);
            _solveQueue.Enqueue(new CoverageRequest(
                CoverageRequestKind.EnsureActiveAndFeedersSync,
                xMeters,
                zMeters,
                l3x,
                l3z,
                includeUpstreamFeedersInL8,
                maxLazySubBasins: 0,
                cancelGeneration: reqCancelGen,
                done: tcs));
            _hasLastEnqueued = true;
            _lastEnqueuedL3 = (l3x, l3z);
            _lastEnqueuedIncludeFeeders = includeUpstreamFeedersInL8;

            if (!_drainRunning)
            {
                _drainRunning = true;
                runHere = true;
            }
            else
            {
                runHere = false;
            }
        }

        if (runHere)
            DrainCoverageQueueLoop(stopAfter: tcs);

        try
        {
            return tcs.Task.GetAwaiter().GetResult();
        }
        catch (OperationCanceledException) when (IsGenerationCancelled(reqCancelGen))
        {
            return LatestStatus;
        }
    }

    /// <summary>
    /// Ensures Stage A (L8 Voronoi sectors) and ALL natural Stage B sub-basins intersecting the canonical
    /// snapped L8 (13,122 m) square containing (<paramref name="xMeters"/>, <paramref name="zMeters"/>)
    /// are solved in upstream-to-downstream topological order (prioritizing the active sub-basin and its
    /// L8-bounded upstream feeders first, then remaining L8 sub-basins by closest distance). Serializes cleanly
    /// through the strict FIFO queue.
    /// </summary>
    public StageBCoverageStatus EnsureL8CoverageAround(
        Meter xMeters,
        Meter zMeters,
        bool includeUpstreamFeedersInL8 = true,
        Action<int, int>? progressCallback = null)
    {
        if (Volatile.Read(ref _disposed) != 0)
            return LatestStatus;

        long l3x = WorldGrid.WorldToCoordLong(WorldGridLevel.L3, xMeters);
        long l3z = WorldGrid.WorldToCoordLong(WorldGridLevel.L3, zMeters);
        var tcs = new TaskCompletionSource<StageBCoverageStatus>(TaskCreationOptions.RunContinuationsAsynchronously);

        bool runHere;
        int reqCancelGen;
        lock (_queueLock)
        {
            if (Volatile.Read(ref _disposed) != 0)
                return LatestStatus;

            reqCancelGen = Volatile.Read(ref _cancelGeneration);
            _solveQueue.Enqueue(new CoverageRequest(
                CoverageRequestKind.EnsureL8Sync,
                xMeters,
                zMeters,
                l3x,
                l3z,
                includeUpstreamFeedersInL8,
                maxLazySubBasins: int.MaxValue,
                cancelGeneration: reqCancelGen,
                done: tcs,
                progressCallback: progressCallback));
            _hasLastEnqueued = false;

            if (!_drainRunning)
            {
                _drainRunning = true;
                runHere = true;
            }
            else
            {
                runHere = false;
            }
        }

        if (runHere)
            DrainCoverageQueueLoop(stopAfter: tcs);

        try
        {
            return tcs.Task.GetAwaiter().GetResult();
        }
        catch (OperationCanceledException) when (IsGenerationCancelled(reqCancelGen))
        {
            return LatestStatus;
        }
    }

    /// <summary>
    /// Non-blocking fire-and-forget enqueue onto the strict FIFO Stage B L8 coverage queue for live play.
    /// Deduplicates consecutive identical L3 positions, automatically flush-batches when &gt;= 4 items are
    /// pending (taking the union of newly exposed L8 sub-basins in arrival and topological order), and
    /// advances remaining L8 coverage smoothly after every flush.
    /// </summary>
    public void EnqueueL8CoverageAround(
        Meter xMeters,
        Meter zMeters,
        bool includeUpstreamFeedersInL8 = true)
    {
        if (Volatile.Read(ref _disposed) != 0)
            return;

        long l3x = WorldGrid.WorldToCoordLong(WorldGridLevel.L3, xMeters);
        long l3z = WorldGrid.WorldToCoordLong(WorldGridLevel.L3, zMeters);

        lock (_queueLock)
        {
            if (Volatile.Read(ref _disposed) != 0)
                return;

            var l3Pos = (l3x, l3z);
            if (_solveQueue.Count > 0
                && _hasLastEnqueued
                && _lastEnqueuedL3 == l3Pos
                && _lastEnqueuedIncludeFeeders == includeUpstreamFeedersInL8)
            {
                return;
            }

            int reqCancelGen = Volatile.Read(ref _cancelGeneration);
            _solveQueue.Enqueue(new CoverageRequest(
                CoverageRequestKind.EnqueueL8Coverage,
                xMeters,
                zMeters,
                l3x,
                l3z,
                includeUpstreamFeedersInL8,
                maxLazySubBasins: 1,
                cancelGeneration: reqCancelGen,
                done: null));
            _hasLastEnqueued = true;
            _lastEnqueuedL3 = l3Pos;
            _lastEnqueuedIncludeFeeders = includeUpstreamFeedersInL8;

            EnsureStageBWorkerStartedLocked();
            Monitor.PulseAll(_queueLock);
        }
    }

    private void EnsureStageBWorkerStartedLocked()
    {
        if (_workerStarted || Volatile.Read(ref _disposed) != 0)
            return;
        _workerStarted = true;
        _workerThread = new Thread(StageBBackgroundWorkerLoop)
        {
            IsBackground = true,
            Priority = ThreadPriority.BelowNormal,
            Name = "StageB-L8",
        };
        _workerThread.Start();
    }

    private void StageBBackgroundWorkerLoop()
    {
        while (true)
        {
            lock (_queueLock)
            {
                while (Volatile.Read(ref _disposed) == 0
                    && (_solveQueue.Count == 0 || _drainRunning))
                {
                    Monitor.Wait(_queueLock);
                }

                if (Volatile.Read(ref _disposed) != 0)
                {
                    Monitor.PulseAll(_queueLock);
                    return;
                }

                _drainRunning = true;
            }

            DrainCoverageQueueLoop(stopAfter: null);
        }
    }

    /// <summary>
    /// Advances Stage B coverage across the L8 (13,122 m) square centered on (<paramref name="xMeters"/>,
    /// <paramref name="zMeters"/>), prioritizing the active sub-basin and its L8-bounded upstream feeders
    /// first in topological order, then remaining L8 sub-basins in closest-first topological order without
    /// thrashing the LRU cache. Serializes cleanly through the strict FIFO coverage queue.
    /// </summary>
    public StageBCoverageStatus StepLazyL8Expansion(
        Meter xMeters,
        Meter zMeters,
        int maxSubBasinsPerCall = 1)
    {
        if (Volatile.Read(ref _disposed) != 0)
            return LatestStatus;

        long l3x = WorldGrid.WorldToCoordLong(WorldGridLevel.L3, xMeters);
        long l3z = WorldGrid.WorldToCoordLong(WorldGridLevel.L3, zMeters);
        var tcs = new TaskCompletionSource<StageBCoverageStatus>(TaskCreationOptions.RunContinuationsAsynchronously);

        bool runHere;
        int reqCancelGen;
        lock (_queueLock)
        {
            if (Volatile.Read(ref _disposed) != 0)
                return LatestStatus;

            reqCancelGen = Volatile.Read(ref _cancelGeneration);
            _solveQueue.Enqueue(new CoverageRequest(
                CoverageRequestKind.StepLazyL8Sync,
                xMeters,
                zMeters,
                l3x,
                l3z,
                includeUpstreamFeedersInL8: true,
                maxLazySubBasins: maxSubBasinsPerCall,
                cancelGeneration: reqCancelGen,
                done: tcs));
            _hasLastEnqueued = false;

            if (!_drainRunning)
            {
                _drainRunning = true;
                runHere = true;
            }
            else
            {
                runHere = false;
            }
        }

        if (runHere)
            DrainCoverageQueueLoop(stopAfter: tcs);

        try
        {
            return tcs.Task.GetAwaiter().GetResult();
        }
        catch (OperationCanceledException) when (IsGenerationCancelled(reqCancelGen))
        {
            return LatestStatus;
        }
    }

    [MethodImpl(MethodImplOptions.AggressiveInlining)]
    private bool IsGenerationCancelled(int cancelGeneration)
        => Volatile.Read(ref _disposed) != 0 || Volatile.Read(ref _cancelGeneration) != cancelGeneration;

    /// <summary>
    /// Drops all pending background coverage requests, signals the active FIFO consumer to stop between
    /// sub-basins via a monotonic cancel generation, and waits cleanly for the pre-cancel batch to become
    /// idle. Future requests submitted after cancellation use the new generation and are never bricked.
    /// </summary>
    public void DrainAndCancelBackgroundQueue()
    {
        List<TaskCompletionSource<StageBCoverageStatus>>? cancelledWaiters = null;
        int targetGen;
        lock (_queueLock)
        {
            targetGen = Interlocked.Increment(ref _cancelGeneration);
            while (_solveQueue.Count > 0)
            {
                CoverageRequest dropped = _solveQueue.Dequeue();
                if (dropped.Done is not null)
                {
                    cancelledWaiters ??= new List<TaskCompletionSource<StageBCoverageStatus>>();
                    cancelledWaiters.Add(dropped.Done);
                }
            }
            _hasLastEnqueued = false;
            Monitor.PulseAll(_queueLock);
        }

        if (cancelledWaiters is not null)
        {
            for (int i = 0; i < cancelledWaiters.Count; i++)
                cancelledWaiters[i].TrySetCanceled();
        }

        long deadlineTicks = Stopwatch.GetTimestamp() + Stopwatch.Frequency * ShutdownWaitSeconds;
        lock (_queueLock)
        {
            while (_drainRunning && (Volatile.Read(ref _disposed) != 0 || _activeDrainCancelGen < targetGen))
            {
                long remainingTicks = deadlineTicks - Stopwatch.GetTimestamp();
                if (remainingTicks <= 0L)
                    break;
                int waitMs = (int)Math.Clamp((remainingTicks * 1000L) / Stopwatch.Frequency, 1L, 100L);
                Monitor.Wait(_queueLock, waitMs);
            }
        }
    }

    /// <summary>Cancels and drains the FIFO background coverage worker permanently for clean shutdown.</summary>
    public void Dispose()
    {
        Volatile.Write(ref _disposed, 1);
        DrainAndCancelBackgroundQueue();
        Thread? worker;
        lock (_queueLock)
        {
            worker = _workerThread;
            Monitor.PulseAll(_queueLock);
        }
        if (worker is not null && worker.IsAlive && Thread.CurrentThread != worker)
            worker.Join(TimeSpan.FromMilliseconds(5000));
    }

    private void DrainCoverageQueueLoop(TaskCompletionSource<StageBCoverageStatus>? stopAfter)
    {
        var batch = new List<CoverageRequest>(8);
        bool handedOff = false;

        try
        {
            while (true)
            {
                batch.Clear();
                CoverageRequest first;
                int remainingAfterFirst;
                int batchCancelGen;
                List<TaskCompletionSource<StageBCoverageStatus>>? cancelledWaiters = null;

                lock (_queueLock)
                {
                    if (Volatile.Read(ref _disposed) != 0)
                    {
                        while (_solveQueue.Count > 0)
                        {
                            CoverageRequest dropped = _solveQueue.Dequeue();
                            if (dropped.Done is not null)
                            {
                                cancelledWaiters ??= new List<TaskCompletionSource<StageBCoverageStatus>>();
                                cancelledWaiters.Add(dropped.Done);
                            }
                        }
                        _drainRunning = false;
                        _hasLastEnqueued = false;
                        Monitor.PulseAll(_queueLock);
                        handedOff = true;
                    }
                    else
                    {
                        int currentGen = Volatile.Read(ref _cancelGeneration);
                        while (_solveQueue.Count > 0 && _solveQueue.Peek().CancelGeneration != currentGen)
                        {
                            CoverageRequest stale = _solveQueue.Dequeue();
                            if (stale.Done is not null)
                            {
                                cancelledWaiters ??= new List<TaskCompletionSource<StageBCoverageStatus>>();
                                cancelledWaiters.Add(stale.Done);
                            }
                        }

                        if (_solveQueue.Count == 0)
                        {
                            _drainRunning = false;
                            _hasLastEnqueued = false;
                            Monitor.PulseAll(_queueLock);
                            handedOff = true;
                        }
                        else
                        {
                            first = _solveQueue.Dequeue();
                            batchCancelGen = first.CancelGeneration;
                            _activeDrainCancelGen = batchCancelGen;
                            remainingAfterFirst = _solveQueue.Count;
                            if (remainingAfterFirst == 0)
                                _hasLastEnqueued = false;
                            goto Dequeued;
                        }
                    }
                }

                if (cancelledWaiters is not null)
                {
                    for (int i = 0; i < cancelledWaiters.Count; i++)
                        cancelledWaiters[i].TrySetCanceled();
                }
                return;

            Dequeued:
                if (cancelledWaiters is not null)
                {
                    for (int i = 0; i < cancelledWaiters.Count; i++)
                        cancelledWaiters[i].TrySetCanceled();
                }

                batch.Add(first);

                // Automatic flush-batching: when >= BatchFlushThreshold (4) items are pending, coalesce
                // consecutive background / active-feeder coverage requests into a single union flush in arrival order.
                bool batchable = first.Kind == CoverageRequestKind.EnqueueL8Coverage
                    || first.Kind == CoverageRequestKind.EnsureActiveAndFeedersSync;
                if (batchable && remainingAfterFirst >= BatchFlushThreshold - 1)
                {
                    lock (_queueLock)
                    {
                        while (_solveQueue.Count > 0 && !IsGenerationCancelled(batchCancelGen))
                        {
                            CoverageRequest next = _solveQueue.Peek();
                            if (next.CancelGeneration != batchCancelGen
                                || (next.Kind != CoverageRequestKind.EnqueueL8Coverage
                                    && next.Kind != CoverageRequestKind.EnsureActiveAndFeedersSync))
                                break;
                            batch.Add(_solveQueue.Dequeue());
                        }
                        if (_solveQueue.Count == 0)
                            _hasLastEnqueued = false;
                    }
                }

                Exception? batchError = null;
                StageBCoverageStatus batchStatus = default;
                try
                {
                    if (first.Kind == CoverageRequestKind.EnsureL8Sync)
                    {
                        batchStatus = StepLazyL8ExpansionCore(
                            first.XMeters,
                            first.ZMeters,
                            int.MaxValue,
                            first.IncludeUpstreamFeedersInL8,
                            checkCancel: false,
                            cancelGeneration: batchCancelGen,
                            progressCallback: first.ProgressCallback);
                    }
                    else if (first.Kind == CoverageRequestKind.StepLazyL8Sync)
                    {
                        batchStatus = StepLazyL8ExpansionCore(
                            first.XMeters,
                            first.ZMeters,
                            first.MaxLazySubBasins,
                            first.IncludeUpstreamFeedersInL8,
                            checkCancel: false,
                            cancelGeneration: batchCancelGen,
                            progressCallback: null);
                    }
                    else
                    {
                        batchStatus = ExecuteCoverageFlushBatchOnConsumer(batch, batchCancelGen);
                    }
                }
                catch (Exception ex)
                {
                    batchError = ex;
                }

                bool completedStopTarget = false;
                for (int bi = 0; bi < batch.Count; bi++)
                {
                    TaskCompletionSource<StageBCoverageStatus>? done = batch[bi].Done;
                    if (done is not null)
                    {
                        if (batchError is not null)
                            done.TrySetException(batchError);
                        else
                            done.TrySetResult(batchStatus);

                        if (stopAfter is not null && ReferenceEquals(done, stopAfter))
                            completedStopTarget = true;
                    }
                }

                if (completedStopTarget)
                {
                    lock (_queueLock)
                    {
                        _drainRunning = false;
                        if (_solveQueue.Count == 0)
                            _hasLastEnqueued = false;
                        else if (Volatile.Read(ref _disposed) == 0)
                            EnsureStageBWorkerStartedLocked();
                        Monitor.PulseAll(_queueLock);
                        handedOff = true;
                    }
                    return;
                }

                // Notify any DrainAndCancelBackgroundQueue caller waiting for this generation to finish.
                if (Volatile.Read(ref _cancelGeneration) != batchCancelGen)
                {
                    lock (_queueLock)
                    {
                        _activeDrainCancelGen = Volatile.Read(ref _cancelGeneration);
                        Monitor.PulseAll(_queueLock);
                    }
                }
            }
        }
        finally
        {
            if (!handedOff)
            {
                lock (_queueLock)
                {
                    if (_drainRunning)
                    {
                        _drainRunning = false;
                        if (_solveQueue.Count == 0)
                            _hasLastEnqueued = false;
                        else if (Volatile.Read(ref _disposed) == 0)
                            EnsureStageBWorkerStartedLocked();
                        Monitor.PulseAll(_queueLock);
                    }
                }
            }
        }
    }

    private StageBCoverageStatus ExecuteCoverageFlushBatchOnConsumer(List<CoverageRequest> batch, int cancelGeneration)
    {
        bool isBackgroundOnly = true;
        bool stepLazyL8AfterFlush = false;
        for (int bi = 0; bi < batch.Count; bi++)
        {
            if (batch[bi].Done is not null)
                isBackgroundOnly = false;
            if (batch[bi].Kind == CoverageRequestKind.EnqueueL8Coverage)
                stepLazyL8AfterFlush = true;
        }

        var unionById = new Dictionary<UnifiedSubBasinId, (UnifiedWatershedPartitionResult Partition, UnifiedSubBasinDescriptor Desc)>(16);
        var arrivalOrder = new List<UnifiedSubBasinId>(16);

        HashSet<UnifiedSubBasinId>? lastActiveAndFeedersSet = null;
        HashSet<UnifiedSubBasinId>? lastUpstreamSet = null;

        for (int bi = 0; bi < batch.Count; bi++)
        {
            if (isBackgroundOnly && IsGenerationCancelled(cancelGeneration))
                return LatestStatus;

            CoverageRequest req = batch[bi];
            _voronoi.EnsureL8CoverageAround(req.XMeters, req.ZMeters);

            UnifiedWatershedPartitionResult partition = BuildL8PartitionAndPriorityOrder(
                req.XMeters,
                req.ZMeters,
                req.IncludeUpstreamFeedersInL8,
                out _,
                out UnifiedSubBasinDescriptor activeBasin,
                out List<UnifiedSubBasinDescriptor> activeAndFeedersOrdered,
                out HashSet<UnifiedSubBasinId> upstreamSet);

            for (int i = 0; i < activeAndFeedersOrdered.Count; i++)
            {
                UnifiedSubBasinDescriptor desc = activeAndFeedersOrdered[i];
                if (!unionById.ContainsKey(desc.Id))
                {
                    unionById[desc.Id] = (partition, desc);
                    arrivalOrder.Add(desc.Id);
                }
            }

            if (bi == batch.Count - 1)
            {
                var activeSet = new HashSet<UnifiedSubBasinId>(1) { activeBasin.Id };
                lastActiveAndFeedersSet = activeSet;
                lastUpstreamSet = upstreamSet;
            }
        }

        // Topologically order the arrival-ordered union so every upstream feeder in the batch is solved
        // before any downstream sub-basin (allowing downstream basins to read exact solved PourPointBankfullOutflow).
        var topoUnion = new List<(UnifiedWatershedPartitionResult Partition, UnifiedSubBasinDescriptor Desc)>(arrivalOrder.Count);
        var topoVisited = new HashSet<UnifiedSubBasinId>(arrivalOrder.Count);

        void VisitUnion(UnifiedSubBasinId id)
        {
            if (!topoVisited.Add(id))
                return;
            if (!unionById.TryGetValue(id, out (UnifiedWatershedPartitionResult Partition, UnifiedSubBasinDescriptor Desc) entry))
                return;
            UnifiedSubBasinId[] ups = entry.Desc.UpstreamSubBasinIds;
            for (int i = 0; i < ups.Length; i++)
            {
                if (unionById.ContainsKey(ups[i]))
                    VisitUnion(ups[i]);
            }
            topoUnion.Add(entry);
        }

        for (int i = 0; i < arrivalOrder.Count; i++)
            VisitUnion(arrivalOrder[i]);

        if (lastActiveAndFeedersSet is not null)
            UpdateProtectedIds(lastActiveAndFeedersSet, lastUpstreamSet);

        bool solvedAny = false;
        for (int i = 0; i < topoUnion.Count; i++)
        {
            if (isBackgroundOnly && IsGenerationCancelled(cancelGeneration))
                break;
            if (EnsureBasinSolved(topoUnion[i].Partition, topoUnion[i].Desc))
                solvedAny = true;
        }

        if (solvedAny)
            TrimCacheIfNeeded();

        CoverageRequest lastReq = batch[batch.Count - 1];
        return StepLazyL8ExpansionCore(
            lastReq.XMeters,
            lastReq.ZMeters,
            maxSubBasinsPerCall: stepLazyL8AfterFlush && !IsGenerationCancelled(cancelGeneration) ? 1 : 0,
            includeUpstreamFeedersInL8: lastReq.IncludeUpstreamFeedersInL8,
            checkCancel: isBackgroundOnly,
            cancelGeneration: cancelGeneration,
            progressCallback: null);
    }

    private UnifiedWatershedPartitionResult BuildL8PartitionAndPriorityOrder(
        Meter xMeters,
        Meter zMeters,
        bool includeUpstreamFeedersInL8,
        out List<UnifiedSubBasinDescriptor> orderedL8SubBasins,
        out UnifiedSubBasinDescriptor activeSubBasin,
        out List<UnifiedSubBasinDescriptor> activeAndFeedersOrdered,
        out HashSet<UnifiedSubBasinId> upstreamFeederSet)
    {
        // Snap coverage strictly to the canonical WorldGrid L8 sector containing (xMeters, zMeters)
        // for strict observer independence and zero multi-sector partition blowup.
        long l8Sx = WorldGrid.WorldToCoordLong(WorldGridLevel.L8, xMeters);
        long l8Sz = WorldGrid.WorldToCoordLong(WorldGridLevel.L8, zMeters);
        Meter l8MinX = WorldGrid.CoordMinMeters(WorldGridLevel.L8, l8Sx);
        Meter l8MaxX = WorldGrid.CoordMaxMeters(WorldGridLevel.L8, l8Sx) - BoxUpperEpsMeters;
        Meter l8MinZ = WorldGrid.CoordMinMeters(WorldGridLevel.L8, l8Sz);
        Meter l8MaxZ = WorldGrid.CoordMaxMeters(WorldGridLevel.L8, l8Sz) - BoxUpperEpsMeters;

        UnifiedWatershedPartitionResult partition = GetOrBuildCanonicalPartition(l8Sx, l8Sx, l8Sz, l8Sz);
        List<UnifiedSubBasinDescriptor> l8Basins = CollectSubBasinsIntersectingBox(partition, l8MinX, l8MaxX, l8MinZ, l8MaxZ);

        long activeL3x = WorldGrid.WorldToCoordLong(WorldGridLevel.L3, xMeters);
        long activeL3z = WorldGrid.WorldToCoordLong(WorldGridLevel.L3, zMeters);
        if (!partition.TryGetSubBasinAtL3(activeL3x, activeL3z, out UnifiedSubBasinDescriptor? foundActive) || foundActive is null)
            throw new InvalidOperationException($"Stage B watershed partition did not contain an active sub-basin for L3 cell ({activeL3x}, {activeL3z}).");
        UnifiedSubBasinDescriptor activeBasinLocal = foundActive;

        long l8L3MinX = WorldGrid.WorldToCoordLong(WorldGridLevel.L3, l8MinX);
        long l8L3MaxX = WorldGrid.WorldToCoordLong(WorldGridLevel.L3, l8MaxX);
        long l8L3MinZ = WorldGrid.WorldToCoordLong(WorldGridLevel.L3, l8MinZ);
        long l8L3MaxZ = WorldGrid.WorldToCoordLong(WorldGridLevel.L3, l8MaxZ);

        var l8ById = new Dictionary<UnifiedSubBasinId, UnifiedSubBasinDescriptor>(l8Basins.Count + 1);
        for (int i = 0; i < l8Basins.Count; i++)
            l8ById[l8Basins[i].Id] = l8Basins[i];
        l8ById[activeBasinLocal.Id] = activeBasinLocal;

        var activeAndFeedersLocal = new List<UnifiedSubBasinDescriptor>(8);
        var upstreamFeederLocal = new HashSet<UnifiedSubBasinId>(8);
        var activeVisited = new HashSet<UnifiedSubBasinId>(8);

        void VisitActiveAndFeeders(UnifiedSubBasinDescriptor desc)
        {
            if (!activeVisited.Add(desc.Id))
                return;

            if (includeUpstreamFeedersInL8)
            {
                UnifiedSubBasinId[] ups = desc.UpstreamSubBasinIds;
                for (int i = 0; i < ups.Length; i++)
                {
                    UnifiedSubBasinId upId = ups[i];
                    if (!partition.TryGetSubBasin(upId, out UnifiedSubBasinDescriptor? upDesc) || upDesc is null)
                        continue;
                    if (!DoesBasinOverlapL3Box(upDesc, l8L3MinX, l8L3MaxX, l8L3MinZ, l8L3MaxZ))
                        continue;

                    if (upId != activeBasinLocal.Id)
                        upstreamFeederLocal.Add(upId);
                    l8ById[upId] = upDesc;
                    VisitActiveAndFeeders(upDesc);
                }
            }

            activeAndFeedersLocal.Add(desc);
        }

        VisitActiveAndFeeders(activeBasinLocal);

        // Sort remaining L8 sub-basins by closest distance to player, then emit in strict upstream-to-downstream
        // topological order restricted to L8 so every basin solves strictly after its L8-bounded upstream feeders.
        var remaining = new List<(UnifiedSubBasinDescriptor Desc, Fraction DistSq)>(Math.Max(0, l8ById.Count - activeAndFeedersLocal.Count));
        foreach (UnifiedSubBasinDescriptor d in l8ById.Values)
        {
            if (!activeVisited.Contains(d.Id))
                remaining.Add((d, DistanceSqToBasinCenter(d, xMeters, zMeters)));
        }

        remaining.Sort((a, b) =>
        {
            if (a.DistSq != b.DistSq) return a.DistSq < b.DistSq ? -1 : 1;
            return a.Desc.Id.CompareTo(b.Desc.Id);
        });

        var orderedL8Local = new List<UnifiedSubBasinDescriptor>(l8ById.Count);
        var emitted = new HashSet<UnifiedSubBasinId>(l8ById.Count);
        for (int i = 0; i < activeAndFeedersLocal.Count; i++)
        {
            UnifiedSubBasinDescriptor d = activeAndFeedersLocal[i];
            if (emitted.Add(d.Id))
                orderedL8Local.Add(d);
        }

        void EmitRemainingTopo(UnifiedSubBasinDescriptor desc)
        {
            if (!emitted.Add(desc.Id))
                return;
            UnifiedSubBasinId[] ups = desc.UpstreamSubBasinIds;
            for (int i = 0; i < ups.Length; i++)
            {
                if (l8ById.TryGetValue(ups[i], out UnifiedSubBasinDescriptor? upDesc))
                    EmitRemainingTopo(upDesc);
            }
            orderedL8Local.Add(desc);
        }

        for (int i = 0; i < remaining.Count; i++)
            EmitRemainingTopo(remaining[i].Desc);

        orderedL8SubBasins = orderedL8Local;
        activeSubBasin = activeBasinLocal;
        activeAndFeedersOrdered = activeAndFeedersLocal;
        upstreamFeederSet = upstreamFeederLocal;
        return partition;
    }

    private StageBCoverageStatus StepLazyL8ExpansionCore(
        Meter xMeters,
        Meter zMeters,
        int maxSubBasinsPerCall,
        bool includeUpstreamFeedersInL8,
        bool checkCancel,
        int cancelGeneration,
        Action<int, int>? progressCallback)
    {
        _voronoi.EnsureL8CoverageAround(xMeters, zMeters);

        UnifiedWatershedPartitionResult partition = BuildL8PartitionAndPriorityOrder(
            xMeters,
            zMeters,
            includeUpstreamFeedersInL8,
            out List<UnifiedSubBasinDescriptor> orderedL8,
            out UnifiedSubBasinDescriptor activeBasin,
            out List<UnifiedSubBasinDescriptor> activeAndFeedersOrdered,
            out HashSet<UnifiedSubBasinId> upstreamFeederSet);

        int targetCount = orderedL8.Count;

        var protectedSet = new HashSet<UnifiedSubBasinId>(targetCount + 1);
        protectedSet.Add(activeBasin.Id);
        for (int i = 0; i < targetCount; i++)
            protectedSet.Add(orderedL8[i].Id);
        UpdateProtectedIds(protectedSet, upstreamFeederSet);

        int solvedThisCall = 0;
        if (maxSubBasinsPerCall > 0)
        {
            int alreadySolvedCount = 0;
            if (progressCallback is not null)
            {
                for (int i = 0; i < targetCount; i++)
                {
                    if (_residentBasins.ContainsKey(orderedL8[i].Id))
                        alreadySolvedCount++;
                }
                progressCallback(alreadySolvedCount, targetCount);
            }

            for (int i = 0; i < targetCount && solvedThisCall < maxSubBasinsPerCall; i++)
            {
                if (checkCancel && IsGenerationCancelled(cancelGeneration))
                    break;
                if (EnsureBasinSolved(partition, orderedL8[i]))
                {
                    solvedThisCall++;
                    progressCallback?.Invoke(alreadySolvedCount + solvedThisCall, targetCount);
                }
            }

            if (solvedThisCall > 0)
                TrimCacheIfNeeded();
        }

        int solvedActiveAndFeeders = 0;
        for (int i = 0; i < activeAndFeedersOrdered.Count; i++)
        {
            if (_residentBasins.ContainsKey(activeAndFeedersOrdered[i].Id))
                solvedActiveAndFeeders++;
        }

        int solvedUpstreamFeeders = 0;
        foreach (UnifiedSubBasinId upId in upstreamFeederSet)
        {
            if (_residentBasins.ContainsKey(upId))
                solvedUpstreamFeeders++;
        }

        int solvedL8 = 0;
        for (int i = 0; i < targetCount; i++)
        {
            if (_residentBasins.ContainsKey(orderedL8[i].Id))
                solvedL8++;
        }

        Volatile.Write(ref _solvedUpstreamFeederCount, solvedUpstreamFeeders);
        Volatile.Write(ref _totalUpstreamFeederCount, upstreamFeederSet.Count);

        var status = new StageBCoverageStatus(
            solvedActiveAndFeeders,
            activeAndFeedersOrdered.Count,
            solvedL8,
            targetCount,
            solvedThisCall);
        bool atSteadyState = solvedActiveAndFeeders >= activeAndFeedersOrdered.Count
            && solvedUpstreamFeeders >= upstreamFeederSet.Count
            && status.SolvedL8Count >= targetCount;
        Volatile.Write(ref _l8ExpansionAtSteadyState, atSteadyState ? 1 : 0);

        lock (_statusLock)
            _latestStatus = status;

        return status;
    }

    /// <summary>
    /// O(1) lookup or on-demand solve of the paged L3 (54 m) Stage B container at (<paramref name="l3x"/>, <paramref name="l3z"/>).
    /// </summary>
    public StageBL3Container GetOrSolveL3Container(long l3x, long l3z)
    {
        if (_l3Containers.TryGetValue((l3x, l3z), out StageBL3Container? cached))
        {
            TouchAccess(cached);
            return cached;
        }

        long sx = WorldGrid.ParentCoord(l3x, 5);
        long sz = WorldGrid.ParentCoord(l3z, 5);
        UnifiedWatershedPartitionResult partition = GetOrBuildCanonicalPartition(sx, sx, sz, sz);

        if (!partition.TryGetSubBasinAtL3(l3x, l3z, out UnifiedSubBasinDescriptor? target) || target is null)
            throw new InvalidOperationException($"Stage B watershed partition did not contain a sub-basin for L3 cell ({l3x}, {l3z}).");

        SolveSingleBasin(partition, target, forceResolve: _residentBasins.ContainsKey(target.Id));

        if (_l3Containers.TryGetValue((l3x, l3z), out StageBL3Container? solved))
        {
            TouchAccess(solved);
            TrimCacheIfNeeded(excludeBasinId: target.Id);
            return solved;
        }

        throw new InvalidOperationException($"Stage B container ({l3x}, {l3z}) was not populated after solving sub-basin {target.Id}.");
    }

    /// <summary>
    /// Diagnostic helper returning a transient <see cref="StageBSubBasinOutput"/> for the sub-basin owning
    /// (<paramref name="xMeters"/>, <paramref name="zMeters"/>). Solves and unpacks into paged L3 containers on miss,
    /// or reconstructs transiently from paged L3 containers on hit without retaining rectangular sub-basin buffers.
    /// </summary>
    public StageBSubBasinOutput GetOrSolveBasinAt(Meter xMeters, Meter zMeters)
    {
        long l3x = WorldGrid.WorldToCoordLong(WorldGridLevel.L3, xMeters);
        long l3z = WorldGrid.WorldToCoordLong(WorldGridLevel.L3, zMeters);
        return GetOrSolveBasinAtL3(l3x, l3z);
    }

    /// <summary>
    /// Diagnostic helper returning a transient <see cref="StageBSubBasinOutput"/> for the sub-basin owning L3 cell
    /// (<paramref name="l3x"/>, <paramref name="l3z"/>) without retaining rectangular sub-basin buffers in cache.
    /// </summary>
    public StageBSubBasinOutput GetOrSolveBasinAtL3(long l3x, long l3z)
    {
        long sx = WorldGrid.ParentCoord(l3x, 5);
        long sz = WorldGrid.ParentCoord(l3z, 5);
        UnifiedWatershedPartitionResult partition = GetOrBuildCanonicalPartition(sx, sx, sz, sz);

        if (!partition.TryGetSubBasinAtL3(l3x, l3z, out UnifiedSubBasinDescriptor? target) || target is null)
            throw new InvalidOperationException($"Stage B watershed partition did not contain a sub-basin for L3 cell ({l3x}, {l3z}).");

        bool needTrim = false;
        if (!_residentBasins.ContainsKey(target.Id)
            || !_solvedBasinOutflows.TryGetValue(target.Id, out DischargeM3PerSec outflow))
        {
            outflow = SolveSingleBasin(partition, target, forceResolve: false);
            needTrim = true;
        }

        if (TryReconstructTransientSubBasinOutput(target, outflow, out StageBSubBasinOutput? reconstructed)
            && reconstructed is not null)
        {
            if (needTrim)
                TrimCacheIfNeeded(excludeBasinId: target.Id);
            return reconstructed;
        }

        outflow = SolveSingleBasin(partition, target, forceResolve: true);
        if (TryReconstructTransientSubBasinOutput(target, outflow, out reconstructed) && reconstructed is not null)
        {
            TrimCacheIfNeeded(excludeBasinId: target.Id);
            return reconstructed;
        }

        throw new InvalidOperationException($"Unable to reconstruct transient Stage B output for sub-basin {target.Id}.");
    }

    [MethodImpl(MethodImplOptions.AggressiveInlining)]
    private void ResolveBilinearStencil(
        Meter xMeters,
        Meter zMeters,
        out StageBL3Container c00, out int i00,
        out StageBL3Container c10, out int i10,
        out StageBL3Container c01, out int i01,
        out StageBL3Container c11, out int i11,
        out Fraction w00, out Fraction w10, out Fraction w01, out Fraction w11)
    {
        Fraction fx = xMeters / WorldGrid.L0Meters;
        Fraction fz = zMeters / WorldGrid.L0Meters;
        long gx0 = fx.FloorToLong();
        long gz0 = fz.FloorToLong();
        Fraction tx = ((xMeters - WorldGrid.CoordCenterMeters(WorldGridLevel.L0, gx0)) / WorldGrid.L0Meters).Limit01();
        Fraction tz = ((zMeters - WorldGrid.CoordCenterMeters(WorldGridLevel.L0, gz0)) / WorldGrid.L0Meters).Limit01();

        Fraction invTx = F1 - tx;
        Fraction invTz = F1 - tz;
        w00 = invTx * invTz;
        w10 = tx * invTz;
        w01 = invTx * tz;
        w11 = tx * tz;

        long l3x0 = WorldGrid.ParentCoord(gx0, 3);
        int lx0 = WorldGrid.LocalChildIndex(gx0, 3);
        long l3z0 = WorldGrid.ParentCoord(gz0, 3);
        int lz0 = WorldGrid.LocalChildIndex(gz0, 3);

        // Fast path (~92.7% of cells): all 4 bilinear corners live inside the SAME L3 container (1 lookup!).
        if (lx0 < StageBL3Container.SideL0 - 1 && lz0 < StageBL3Container.SideL0 - 1)
        {
            StageBL3Container cont = GetOrSolveL3Container(l3x0, l3z0);
            c00 = cont;
            c10 = cont;
            c01 = cont;
            c11 = cont;
            i00 = lz0 * StageBL3Container.SideL0 + lx0;
            i10 = i00 + 1;
            i01 = i00 + StageBL3Container.SideL0;
            i11 = i01 + 1;
            return;
        }

        // Border path (~7.3% of cells): stencil crosses an L3 (54 m) border along X, Z, or both.
        long l3x1 = lx0 < StageBL3Container.SideL0 - 1 ? l3x0 : l3x0 + 1L;
        int lx1 = lx0 < StageBL3Container.SideL0 - 1 ? lx0 + 1 : 0;
        long l3z1 = lz0 < StageBL3Container.SideL0 - 1 ? l3z0 : l3z0 + 1L;
        int lz1 = lz0 < StageBL3Container.SideL0 - 1 ? lz0 + 1 : 0;

        long ownL3x = WorldGrid.WorldToCoordLong(WorldGridLevel.L3, xMeters);
        long ownL3z = WorldGrid.WorldToCoordLong(WorldGridLevel.L3, zMeters);
        StageBL3Container ownCont = GetOrSolveL3Container(ownL3x, ownL3z);

        if (w00 > F0) ResolveBorderCorner(ownCont, ownL3x, ownL3z, l3x0, l3z0, lx0, lz0, out c00, out i00);
        else ClampCornerToOwn(ownCont, ownL3x, ownL3z, l3x0, l3z0, lx0, lz0, out c00, out i00);

        if (w10 > F0) ResolveBorderCorner(ownCont, ownL3x, ownL3z, l3x1, l3z0, lx1, lz0, out c10, out i10);
        else ClampCornerToOwn(ownCont, ownL3x, ownL3z, l3x1, l3z0, lx1, lz0, out c10, out i10);

        if (w01 > F0) ResolveBorderCorner(ownCont, ownL3x, ownL3z, l3x0, l3z1, lx0, lz1, out c01, out i01);
        else ClampCornerToOwn(ownCont, ownL3x, ownL3z, l3x0, l3z1, lx0, lz1, out c01, out i01);

        if (w11 > F0) ResolveBorderCorner(ownCont, ownL3x, ownL3z, l3x1, l3z1, lx1, lz1, out c11, out i11);
        else ClampCornerToOwn(ownCont, ownL3x, ownL3z, l3x1, l3z1, lx1, lz1, out c11, out i11);
    }

    /// <summary>
    /// Non-solving, observer-independent bilinear stencil lookup used during Stage 4 ecohydrology stem
    /// placement. Never triggers nested synchronous Stage B solves across sub-basin borders; neighbor
    /// corners outside <c>ownCont.SourceBasinId</c> clamp cleanly to <c>ownCont</c>'s edge cell.
    /// </summary>
    [MethodImpl(MethodImplOptions.AggressiveInlining)]
    private bool TryResolveBilinearStencilSolvedOnly(
        Meter xMeters,
        Meter zMeters,
        out UnifiedSubBasinId ownBasinId,
        out StageBL3Container c00, out int i00,
        out StageBL3Container c10, out int i10,
        out StageBL3Container c01, out int i01,
        out StageBL3Container c11, out int i11,
        out Fraction w00, out Fraction w10, out Fraction w01, out Fraction w11)
    {
        Fraction fx = xMeters / WorldGrid.L0Meters;
        Fraction fz = zMeters / WorldGrid.L0Meters;
        long gx0 = fx.FloorToLong();
        long gz0 = fz.FloorToLong();
        Fraction tx = ((xMeters - WorldGrid.CoordCenterMeters(WorldGridLevel.L0, gx0)) / WorldGrid.L0Meters).Limit01();
        Fraction tz = ((zMeters - WorldGrid.CoordCenterMeters(WorldGridLevel.L0, gz0)) / WorldGrid.L0Meters).Limit01();

        Fraction invTx = F1 - tx;
        Fraction invTz = F1 - tz;
        w00 = invTx * invTz;
        w10 = tx * invTz;
        w01 = invTx * tz;
        w11 = tx * tz;

        long l3x0 = WorldGrid.ParentCoord(gx0, 3);
        int lx0 = WorldGrid.LocalChildIndex(gx0, 3);
        long l3z0 = WorldGrid.ParentCoord(gz0, 3);
        int lz0 = WorldGrid.LocalChildIndex(gz0, 3);

        if (lx0 < StageBL3Container.SideL0 - 1 && lz0 < StageBL3Container.SideL0 - 1)
        {
            if (!_l3Containers.TryGetValue((l3x0, l3z0), out StageBL3Container? cont))
            {
                ownBasinId = default;
                c00 = c10 = c01 = c11 = null!;
                i00 = i10 = i01 = i11 = 0;
                return false;
            }
            TouchAccess(cont);
            ownBasinId = cont.SourceBasinId;
            c00 = cont;
            c10 = cont;
            c01 = cont;
            c11 = cont;
            int row0 = lz0 * StageBL3Container.SideL0;
            i00 = row0 + lx0;
            i10 = i00 + 1;
            i01 = i00 + StageBL3Container.SideL0;
            i11 = i01 + 1;
            return true;
        }

        long ownL3x = WorldGrid.WorldToCoordLong(WorldGridLevel.L3, xMeters);
        long ownL3z = WorldGrid.WorldToCoordLong(WorldGridLevel.L3, zMeters);
        if (!_l3Containers.TryGetValue((ownL3x, ownL3z), out StageBL3Container? ownCont))
        {
            ownBasinId = default;
            c00 = c10 = c01 = c11 = null!;
            i00 = i10 = i01 = i11 = 0;
            return false;
        }
        TouchAccess(ownCont);
        ownBasinId = ownCont.SourceBasinId;

        long l3x1 = lx0 < StageBL3Container.SideL0 - 1 ? l3x0 : l3x0 + 1L;
        int lx1 = lx0 < StageBL3Container.SideL0 - 1 ? lx0 + 1 : 0;
        long l3z1 = lz0 < StageBL3Container.SideL0 - 1 ? l3z0 : l3z0 + 1L;
        int lz1 = lz0 < StageBL3Container.SideL0 - 1 ? lz0 + 1 : 0;

        if (w00 > F0) ResolveBorderCornerSolvedOnly(ownCont, ownL3x, ownL3z, l3x0, l3z0, lx0, lz0, out c00, out i00);
        else ClampCornerToOwn(ownCont, ownL3x, ownL3z, l3x0, l3z0, lx0, lz0, out c00, out i00);

        if (w10 > F0) ResolveBorderCornerSolvedOnly(ownCont, ownL3x, ownL3z, l3x1, l3z0, lx1, lz0, out c10, out i10);
        else ClampCornerToOwn(ownCont, ownL3x, ownL3z, l3x1, l3z0, lx1, lz0, out c10, out i10);

        if (w01 > F0) ResolveBorderCornerSolvedOnly(ownCont, ownL3x, ownL3z, l3x0, l3z1, lx0, lz1, out c01, out i01);
        else ClampCornerToOwn(ownCont, ownL3x, ownL3z, l3x0, l3z1, lx0, lz1, out c01, out i01);

        if (w11 > F0) ResolveBorderCornerSolvedOnly(ownCont, ownL3x, ownL3z, l3x1, l3z1, lx1, lz1, out c11, out i11);
        else ClampCornerToOwn(ownCont, ownL3x, ownL3z, l3x1, l3z1, lx1, lz1, out c11, out i11);

        return true;
    }

    [MethodImpl(MethodImplOptions.AggressiveInlining)]
    private static void ClampCornerToOwn(
        StageBL3Container ownCont,
        long ownL3x,
        long ownL3z,
        long cornerL3x,
        long cornerL3z,
        int cornerLx,
        int cornerLz,
        out StageBL3Container cont,
        out int localIdx)
    {
        int clampedLx = cornerL3x < ownL3x ? 0 : (cornerL3x > ownL3x ? StageBL3Container.SideL0 - 1 : cornerLx);
        int clampedLz = cornerL3z < ownL3z ? 0 : (cornerL3z > ownL3z ? StageBL3Container.SideL0 - 1 : cornerLz);
        cont = ownCont;
        localIdx = clampedLz * StageBL3Container.SideL0 + clampedLx;
    }

    [MethodImpl(MethodImplOptions.AggressiveInlining)]
    private void ResolveBorderCornerSolvedOnly(
        StageBL3Container ownCont,
        long ownL3x,
        long ownL3z,
        long cornerL3x,
        long cornerL3z,
        int cornerLx,
        int cornerLz,
        out StageBL3Container cont,
        out int localIdx)
    {
        if (cornerL3x == ownL3x && cornerL3z == ownL3z)
        {
            cont = ownCont;
            localIdx = cornerLz * StageBL3Container.SideL0 + cornerLx;
            return;
        }

        if (_l3Containers.TryGetValue((cornerL3x, cornerL3z), out StageBL3Container? nbCont)
            && nbCont.SourceBasinId == ownCont.SourceBasinId)
        {
            TouchAccess(nbCont);
            cont = nbCont;
            localIdx = cornerLz * StageBL3Container.SideL0 + cornerLx;
            return;
        }

        // Clamp to ownCont's edge cell so eco spin-up never triggers neighbor sub-basin solves or
        // depends on whether neighboring sub-basins have been solved yet.
        ClampCornerToOwn(ownCont, ownL3x, ownL3z, cornerL3x, cornerL3z, cornerLx, cornerLz, out cont, out localIdx);
    }

    [MethodImpl(MethodImplOptions.AggressiveInlining)]
    private bool TrySampleCellSurfaceMeters(
        long globalL0X,
        long globalL0Z,
        UnifiedSubBasinId? restrictToBasinId,
        out Meter surfLocalMeters)
    {
        long l3x = WorldGrid.ParentCoord(globalL0X, 3);
        long l3z = WorldGrid.ParentCoord(globalL0Z, 3);
        if (_l3Containers.TryGetValue((l3x, l3z), out StageBL3Container? cont)
            && (!restrictToBasinId.HasValue || cont.SourceBasinId == restrictToBasinId.Value))
        {
            int lx = WorldGrid.LocalChildIndex(globalL0X, 3);
            int lz = WorldGrid.LocalChildIndex(globalL0Z, 3);
            surfLocalMeters = cont.SurfaceElevLocalMeters[lz * StageBL3Container.SideL0 + lx];
            return true;
        }
        surfLocalMeters = Meter.Zero;
        return false;
    }

    [MethodImpl(MethodImplOptions.AggressiveInlining)]
    private void SampleLocal2mBedGradient(
        StageBL3Container cornerCont,
        int cornerIdx,
        UnifiedSubBasinId? restrictToBasinId,
        out Fraction dzDx,
        out Fraction dzDz)
    {
        int lx0 = cornerIdx % StageBL3Container.SideL0;
        int lz0 = cornerIdx / StageBL3Container.SideL0;

        // Fast interior path (~85.7% of cells): all 4 finite-difference neighbors live in cornerCont (zero lookups!).
        if (lx0 > 0 && lx0 < StageBL3Container.SideL0 - 1 && lz0 > 0 && lz0 < StageBL3Container.SideL0 - 1)
        {
            Meter[] surf = cornerCont.SurfaceElevLocalMeters;
            dzDx = (surf[cornerIdx + 1] - surf[cornerIdx - 1]) / TwoCellSpanMeters;
            dzDz = (surf[cornerIdx + StageBL3Container.SideL0] - surf[cornerIdx - StageBL3Container.SideL0]) / TwoCellSpanMeters;
            return;
        }

        long gx = WorldGrid.FirstDescendantCoord(cornerCont.L3X, 3) + lx0;
        long gz = WorldGrid.FirstDescendantCoord(cornerCont.L3Z, 3) + lz0;
        Meter zC = cornerCont.SurfaceElevLocalMeters[cornerIdx];
        bool hasXm = TrySampleCellSurfaceMeters(gx - 1L, gz, restrictToBasinId, out Meter zXm);
        bool hasXp = TrySampleCellSurfaceMeters(gx + 1L, gz, restrictToBasinId, out Meter zXp);
        bool hasZm = TrySampleCellSurfaceMeters(gx, gz - 1L, restrictToBasinId, out Meter zZm);
        bool hasZp = TrySampleCellSurfaceMeters(gx, gz + 1L, restrictToBasinId, out Meter zZp);

        dzDx = (hasXm && hasXp)
            ? (zXp - zXm) / TwoCellSpanMeters
            : (hasXp ? (zXp - zC) / WorldGrid.L0Meters
                : (hasXm ? (zC - zXm) / WorldGrid.L0Meters : F0));
        dzDz = (hasZm && hasZp)
            ? (zZp - zZm) / TwoCellSpanMeters
            : (hasZp ? (zZp - zC) / WorldGrid.L0Meters
                : (hasZm ? (zC - zZm) / WorldGrid.L0Meters : F0));
    }

    [MethodImpl(MethodImplOptions.AggressiveInlining)]
    private void ResolveBorderCorner(
        StageBL3Container ownCont,
        long ownL3x,
        long ownL3z,
        long cornerL3x,
        long cornerL3z,
        int cornerLx,
        int cornerLz,
        out StageBL3Container cont,
        out int localIdx)
    {
        if (cornerL3x == ownL3x && cornerL3z == ownL3z)
        {
            cont = ownCont;
            localIdx = cornerLz * StageBL3Container.SideL0 + cornerLx;
            return;
        }

        cont = GetOrSolveL3Container(cornerL3x, cornerL3z);
        localIdx = cornerLz * StageBL3Container.SideL0 + cornerLx;
    }

    [MethodImpl(MethodImplOptions.AggressiveInlining)]
    public Meter SampleElevationLocalMeters(Meter xMeters, Meter zMeters)
    {
        ResolveBilinearStencil(
            xMeters, zMeters,
            out StageBL3Container c00, out int i00,
            out StageBL3Container c10, out int i10,
            out StageBL3Container c01, out int i01,
            out StageBL3Container c11, out int i11,
            out Fraction w00, out Fraction w10, out Fraction w01, out Fraction w11);

        Fraction z = c00.SurfaceElevLocalMeters[i00].Meters() * w00
                   + c10.SurfaceElevLocalMeters[i10].Meters() * w10
                   + c01.SurfaceElevLocalMeters[i01].Meters() * w01
                   + c11.SurfaceElevLocalMeters[i11].Meters() * w11;
        return Meter.Max(-_valleyDatumAslMeters, Meter.Meters(z));
    }

    public void SampleGeologyState(
        Meter xMeters,
        Meter zMeters,
        out Meter regolithThicknessMeters,
        out Meter bedrockElevLocalMeters,
        out Meter baseGrainD50Meters,
        out Fraction bedrockErodibilityFrac,
        out Fraction fractureWeaknessFrac)
    {
        ResolveBilinearStencil(
            xMeters, zMeters,
            out StageBL3Container c00, out int i00,
            out StageBL3Container c10, out int i10,
            out StageBL3Container c01, out int i01,
            out StageBL3Container c11, out int i11,
            out Fraction w00, out Fraction w10, out Fraction w01, out Fraction w11);

        Fraction reg = c00.RegolithDepthMeters[i00].Meters() * w00
                     + c10.RegolithDepthMeters[i10].Meters() * w10
                     + c01.RegolithDepthMeters[i01].Meters() * w01
                     + c11.RegolithDepthMeters[i11].Meters() * w11;
        Fraction bed = c00.GetBedrockElevLocalMeters(i00).Meters() * w00
                     + c10.GetBedrockElevLocalMeters(i10).Meters() * w10
                     + c01.GetBedrockElevLocalMeters(i01).Meters() * w01
                     + c11.GetBedrockElevLocalMeters(i11).Meters() * w11;
        Fraction d50 = c00.GrainD50Meters[i00].Meters() * w00
                     + c10.GrainD50Meters[i10].Meters() * w10
                     + c01.GrainD50Meters[i01].Meters() * w01
                     + c11.GrainD50Meters[i11].Meters() * w11;
        Fraction erod = c00.BedrockErodFactor[i00] * w00
                      + c10.BedrockErodFactor[i10] * w10
                      + c01.BedrockErodFactor[i01] * w01
                      + c11.BedrockErodFactor[i11] * w11;
        Fraction fracW = c00.FractureWeakness[i00] * w00
                       + c10.FractureWeakness[i10] * w10
                       + c01.FractureWeakness[i01] * w01
                       + c11.FractureWeakness[i11] * w11;

        regolithThicknessMeters = Meter.Max(Meter.Zero, Meter.Meters(reg));
        bedrockElevLocalMeters = Meter.Max(-_valleyDatumAslMeters, Meter.Meters(bed));
        baseGrainD50Meters = Meter.Max(StageBPhysicsConstants.MinD50Meters, Meter.Meters(d50));
        bedrockErodibilityFrac = Fraction.Max(F0, erod);
        fractureWeaknessFrac = fracW.Limit01();
    }

    public LocalFluvialSample SampleAt(
        Meter xMeters,
        Meter zMeters,
        bool includeGeology,
        Fraction flowScaleFrac)
    {
        ResolveBilinearStencil(
            xMeters, zMeters,
            out StageBL3Container c00, out int i00,
            out StageBL3Container c10, out int i10,
            out StageBL3Container c01, out int i01,
            out StageBL3Container c11, out int i11,
            out Fraction w00, out Fraction w10, out Fraction w01, out Fraction w11);

        return EvaluateSampleFromStencil(
            c00, i00, c10, i10, c01, i01, c11, i11,
            w00, w10, w01, w11,
            includeGeology, flowScaleFrac,
            restrictToBasinId: null);
    }

    /// <summary>
    /// Non-solving read-only Stage B sample for already-committed L3 cells. Returns false if the owning
    /// L3 cell has not been solved yet, and never triggers nested Stage B solves across sub-basin borders.
    /// </summary>
    public bool TrySampleSolvedAt(
        Meter xMeters,
        Meter zMeters,
        bool includeGeology,
        Fraction flowScaleFrac,
        out LocalFluvialSample sample)
    {
        if (!TryResolveBilinearStencilSolvedOnly(
                xMeters, zMeters,
                out UnifiedSubBasinId ownBasinId,
                out StageBL3Container c00, out int i00,
                out StageBL3Container c10, out int i10,
                out StageBL3Container c01, out int i01,
                out StageBL3Container c11, out int i11,
                out Fraction w00, out Fraction w10, out Fraction w01, out Fraction w11))
        {
            sample = default;
            return false;
        }

        sample = EvaluateSampleFromStencil(
            c00, i00, c10, i10, c01, i01, c11, i11,
            w00, w10, w01, w11,
            includeGeology, flowScaleFrac,
            restrictToBasinId: ownBasinId);
        return true;
    }

    private LocalFluvialSample EvaluateSampleFromStencil(
        StageBL3Container c00, int i00,
        StageBL3Container c10, int i10,
        StageBL3Container c01, int i01,
        StageBL3Container c11, int i11,
        Fraction w00, Fraction w10, Fraction w01, Fraction w11,
        bool includeGeology,
        Fraction flowScaleFrac,
        UnifiedSubBasinId? restrictToBasinId)
    {

        Meter minLocalSeaLevel = -_valleyDatumAslMeters;
        Meter zSurf = Meter.Max(
            minLocalSeaLevel,
            Meter.Meters(
                c00.SurfaceElevLocalMeters[i00].Meters() * w00
              + c10.SurfaceElevLocalMeters[i10].Meters() * w10
              + c01.SurfaceElevLocalMeters[i01].Meters() * w01
              + c11.SurfaceElevLocalMeters[i11].Meters() * w11));

        Meter reg = Meter.Zero;
        Meter bed = Meter.Max(minLocalSeaLevel, zSurf);
        Meter d50 = StageBPhysicsConstants.MinD50Meters;
        Fraction erod = F1;
        Fraction fracW = F0;
        if (includeGeology)
        {
            reg = Meter.Max(Meter.Zero, Meter.Meters(
                c00.RegolithDepthMeters[i00].Meters() * w00
              + c10.RegolithDepthMeters[i10].Meters() * w10
              + c01.RegolithDepthMeters[i01].Meters() * w01
              + c11.RegolithDepthMeters[i11].Meters() * w11));
            bed = Meter.Max(minLocalSeaLevel, Meter.Meters(
                c00.GetBedrockElevLocalMeters(i00).Meters() * w00
              + c10.GetBedrockElevLocalMeters(i10).Meters() * w10
              + c01.GetBedrockElevLocalMeters(i01).Meters() * w01
              + c11.GetBedrockElevLocalMeters(i11).Meters() * w11));
            d50 = Meter.Max(StageBPhysicsConstants.MinD50Meters, Meter.Meters(
                c00.GrainD50Meters[i00].Meters() * w00
              + c10.GrainD50Meters[i10].Meters() * w10
              + c01.GrainD50Meters[i01].Meters() * w01
              + c11.GrainD50Meters[i11].Meters() * w11));
            erod = Fraction.Max(F0,
                c00.BedrockErodFactor[i00] * w00
              + c10.BedrockErodFactor[i10] * w10
              + c01.BedrockErodFactor[i01] * w01
              + c11.BedrockErodFactor[i11] * w11);
            fracW = (c00.FractureWeakness[i00] * w00
                   + c10.FractureWeakness[i10] * w10
                   + c01.FractureWeakness[i01] * w01
                   + c11.FractureWeakness[i11] * w11).Limit01();
        }

        Fraction wet = (c00.WetnessFrac[i00] * w00 + c10.WetnessFrac[i10] * w10 + c01.WetnessFrac[i01] * w01 + c11.WetnessFrac[i11] * w11).Limit01();
        Meter carve = Meter.Max(Meter.Zero, Meter.Meters(
            c00.BedCarveMeters[i00].Meters() * w00
          + c10.BedCarveMeters[i10].Meters() * w10
          + c01.BedCarveMeters[i01].Meters() * w01
          + c11.BedCarveMeters[i11].Meters() * w11));
        Meter distW = Meter.Max(Meter.Zero, Meter.Meters(
            c00.DistToWaterMeters[i00].Meters() * w00
          + c10.DistToWaterMeters[i10].Meters() * w10
          + c01.DistToWaterMeters[i01].Meters() * w01
          + c11.DistToWaterMeters[i11].Meters() * w11));

        bool wet00 = w00 > F0 && c00.IsWetCorner(i00);
        bool wet10 = w10 > F0 && c10.IsWetCorner(i10);
        bool wet01 = w01 > F0 && c01.IsWetCorner(i01);
        bool wet11 = w11 > F0 && c11.IsWetCorner(i11);

        if (!(wet00 || wet10 || wet01 || wet11))
        {
            return new LocalFluvialSample(
                zSurf, reg, bed,
                DischargeM3PerSec.Zero, zSurf, Meter.Zero, Meter.Zero,
                F0, F0, Fraction.Min(wet, StageBPhysicsConstants.MaxDryBankWetnessFrac),
                carve, distW,
                SpeedMps.Zero, ChannelSlope.Zero, FroudeNumber.Zero,
                d50, erod, fracW, isStandingPond: false);
        }

        Fraction clampedScale = flowScaleFrac.LimitTo(StageBPhysicsConstants.MinFlowScaleFrac, StageBPhysicsConstants.MaxFlowScaleFrac);
        bool hasLiveFlowScale = (clampedScale - F1).Abs() > StageBPhysicsConstants.FlowScaleUnityEpsFrac;

        Fraction sumW = F0, wySum = F0, qSum = F0, pondW = F0;
        Meter maxCornerDepth = Meter.Zero;

        if (wet00) AccumulateWetCorner(c00, i00, w00, ref sumW, ref wySum, ref qSum, ref pondW, ref maxCornerDepth);
        if (wet10) AccumulateWetCorner(c10, i10, w10, ref sumW, ref wySum, ref qSum, ref pondW, ref maxCornerDepth);
        if (wet01) AccumulateWetCorner(c01, i01, w01, ref sumW, ref wySum, ref qSum, ref pondW, ref maxCornerDepth);
        if (wet11) AccumulateWetCorner(c11, i11, w11, ref sumW, ref wySum, ref qSum, ref pondW, ref maxCornerDepth);

        Meter waterY = zSurf;
        Meter depth = Meter.Zero;
        DischargeM3PerSec q = DischargeM3PerSec.Zero;
        Meter halfW = Meter.Zero;
        SpeedMps spd = SpeedMps.Zero;
        ChannelSlope slp = ChannelSlope.Zero;
        FroudeNumber fr = FroudeNumber.Zero;
        Fraction fx = F0;
        Fraction fz = F0;
        bool isPond = false;

        if (sumW > F1e_6)
        {
            Meter candWy = Meter.Meters(wySum / sumW);
            DischargeM3PerSec candQ = DischargeM3PerSec.M3PerSec(qSum / sumW);
            bool pondHere = pondW >= F0_5 * sumW;

            Meter candHalfW = pondHere ? M4_0 : Meter.Zero;
            SpeedMps candSpd = SpeedMps.Zero;
            ChannelSlope candSlp = ChannelSlope.Zero;
            FroudeNumber candFr = FroudeNumber.Zero;
            Fraction candFx = F0;
            Fraction candFz = F0;

            if (!pondHere && candQ > DischargeM3PerSec.Zero)
            {
                StageBL3Container gradCont = c00;
                int gradIdx = i00;
                Fraction bestWetW = F0;
                if (wet00 && w00 > bestWetW) { bestWetW = w00; gradCont = c00; gradIdx = i00; }
                if (wet10 && w10 > bestWetW) { bestWetW = w10; gradCont = c10; gradIdx = i10; }
                if (wet01 && w01 > bestWetW) { bestWetW = w01; gradCont = c01; gradIdx = i01; }
                if (wet11 && w11 > bestWetW) { gradCont = c11; gradIdx = i11; }

                SampleLocal2mBedGradient(gradCont, gradIdx, restrictToBasinId, out Fraction dzDx, out Fraction dzDz);
                Fraction gradMag = (dzDx * dzDx + dzDz * dzDz).Sqrt();
                if (gradMag > F1e_6)
                {
                    candFx = -dzDx / gradMag;
                    candFz = -dzDz / gradMag;
                }

                ChannelSlope hydSlope = ChannelSlope.Max(StageBPhysicsConstants.MinHydSlope, ChannelSlope.Ratio(gradMag));
                candSlp = hydSlope;
                HydrologyField.SolveOpenChannelHydraulics(
                    candQ, hydSlope,
                    out Meter wRef, out _, out Meter hCenterRef, out candSpd, out _, out candFr);
                candHalfW = Meter.Max(StageBPhysicsConstants.MinChannelWidthMeters * F0_5, wRef * F0_5);

                if (hasLiveFlowScale)
                {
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
            }

            Meter candDepth = candWy - zSurf;
            if (candDepth > Meter.Zero && (pondHere || sumW >= F0_20 || maxCornerDepth > Meter.Zero))
            {
                waterY = candWy;
                depth = candDepth;
                q = pondHere ? DischargeM3PerSec.Max(StageBPhysicsConstants.MinRillBaseQM3PerSec, candQ) : candQ;
                halfW = candHalfW;
                slp = pondHere ? ChannelSlope.Zero : candSlp;
                Meter refD = Meter.Max(maxCornerDepth, candDepth);
                spd = pondHere ? SpeedMps.Zero : TaperShallowBankSpeed(candSpd, candDepth, refD);
                fr = pondHere ? FroudeNumber.Zero : candFr;
                fx = candFx;
                fz = candFz;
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
    private static void AccumulateWetCorner(
        StageBL3Container cont,
        int idx,
        Fraction weight,
        ref Fraction sumW,
        ref Fraction wySum,
        ref Fraction qSum,
        ref Fraction pondW,
        ref Meter maxCornerDepth)
    {
        if (weight <= F0) return;

        Meter d = cont.WaterDepthMeters[idx];
        sumW += weight;
        wySum += (cont.SurfaceElevLocalMeters[idx] + d).Meters() * weight;
        qSum += cont.GetBaseDischargeM3PerSec(idx).CubicMetersPerSec() * weight;
        if (cont.IsStandingPond(idx)) pondW += weight;
        if (d > maxCornerDepth) maxCornerDepth = d;
    }

    [MethodImpl(MethodImplOptions.AggressiveInlining)]
    private static SpeedMps TaperShallowBankSpeed(
        SpeedMps channelSpeedMps,
        Meter localDepthMeters,
        Meter referenceChannelDepthMeters)
    {
        if (channelSpeedMps <= SpeedMps.Zero || localDepthMeters <= Meter.Zero)
            return SpeedMps.Zero;

        Meter fullSpeedDepth = Meter.Max(M0_05, referenceChannelDepthMeters * F0_55);
        if (localDepthMeters >= fullSpeedDepth)
            return channelSpeedMps;

        Fraction depthRatio = (localDepthMeters / fullSpeedDepth).Limit01();
        return channelSpeedMps * depthRatio.Pow(TwoThirdsFrac);
    }

    public bool HasFluvialActivityInL3Cell(long l3x, long l3z)
        => GetOrSolveL3Container(l3x, l3z).HasFluvialActivity;

    public void CollectStreamSegmentsInBounds(
        Meter minXMeters,
        Meter minZMeters,
        Meter maxXMeters,
        Meter maxZMeters,
        List<StreamReachSegment> destination)
    {
        if (destination is null) throw new ArgumentNullException(nameof(destination));

        Meter minX = Meter.Min(minXMeters, maxXMeters);
        Meter maxX = Meter.Max(minXMeters, maxXMeters);
        Meter minZ = Meter.Min(minZMeters, maxZMeters);
        Meter maxZ = Meter.Max(minZMeters, maxZMeters);

        long l3x0 = WorldGrid.WorldToCoordLong(WorldGridLevel.L3, minX - SegmentPadMeters);
        long l3x1 = WorldGrid.WorldToCoordLong(WorldGridLevel.L3, maxX + SegmentPadMeters);
        long l3z0 = WorldGrid.WorldToCoordLong(WorldGridLevel.L3, minZ - SegmentPadMeters);
        long l3z1 = WorldGrid.WorldToCoordLong(WorldGridLevel.L3, maxZ + SegmentPadMeters);

        HashSet<(long, long, long, long)>? seen = (l3x0 != l3x1 || l3z0 != l3z1)
            ? new HashSet<(long, long, long, long)>(64)
            : null;
        Fraction f2 = Fraction.Of(2.0);
        Meter oneM = Meter.Create(1.0);

        for (long l3z = l3z0; l3z <= l3z1; l3z++)
        {
            for (long l3x = l3x0; l3x <= l3x1; l3x++)
            {
                StreamReachSegment[] segs = GetOrSolveL3Container(l3x, l3z).StreamSegments;
                for (int i = 0; i < segs.Length; i++)
                {
                    StreamReachSegment seg = segs[i];
                    Meter segPad = Meter.Max(seg.StartWidthMeters, seg.EndWidthMeters) * F0_5 + oneM;
                    Meter sMinX = Meter.Min(seg.StartXMeters, seg.EndXMeters) - segPad;
                    Meter sMaxX = Meter.Max(seg.StartXMeters, seg.EndXMeters) + segPad;
                    if (sMaxX < minX || sMinX > maxX) continue;
                    Meter sMinZ = Meter.Min(seg.StartZMeters, seg.EndZMeters) - segPad;
                    Meter sMaxZ = Meter.Max(seg.StartZMeters, seg.EndZMeters) + segPad;
                    if (sMaxZ < minZ || sMinZ > maxZ) continue;

                    if (seen is not null)
                    {
                        long qax = (seg.StartXMeters.Meters() * f2).RoundToLong();
                        long qaz = (seg.StartZMeters.Meters() * f2).RoundToLong();
                        long qbx = (seg.EndXMeters.Meters() * f2).RoundToLong();
                        long qbz = (seg.EndZMeters.Meters() * f2).RoundToLong();
                        var uKey = (qax < qbx || (qax == qbx && qaz <= qbz))
                            ? (qax, qaz, qbx, qbz)
                            : (qbx, qbz, qax, qaz);
                        if (!seen.Add(uKey)) continue;
                    }

                    destination.Add(seg);
                }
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

        long ownL3x = WorldGrid.WorldToCoordLong(WorldGridLevel.L3, xMeters);
        long ownL3z = WorldGrid.WorldToCoordLong(WorldGridLevel.L3, zMeters);
        StageBL3Container ownCont = GetOrSolveL3Container(ownL3x, ownL3z);
        return FindNearestStreamCore(xMeters, zMeters, maxSearchRadiusMeters, ownL3x, ownL3z, ownCont, restrictToSameBasin: false);
    }

    /// <summary>
    /// Non-solving, observer-independent nearest-stream lookup restricted to the owning L3 container's
    /// already-committed sub-basin. Returns false if the owning L3 cell has not been solved yet.
    /// </summary>
    public bool TryFindNearestStreamSolved(
        Meter xMeters,
        Meter zMeters,
        Meter maxSearchRadiusMeters,
        out NearestStreamSample nearest)
    {
        if (maxSearchRadiusMeters < Meter.Zero)
        {
            nearest = NearestStreamSample.None;
            return true;
        }

        long ownL3x = WorldGrid.WorldToCoordLong(WorldGridLevel.L3, xMeters);
        long ownL3z = WorldGrid.WorldToCoordLong(WorldGridLevel.L3, zMeters);
        if (!_l3Containers.TryGetValue((ownL3x, ownL3z), out StageBL3Container? ownCont))
        {
            nearest = NearestStreamSample.None;
            return false;
        }
        TouchAccess(ownCont);
        nearest = FindNearestStreamCore(xMeters, zMeters, maxSearchRadiusMeters, ownL3x, ownL3z, ownCont, restrictToSameBasin: true);
        return true;
    }

    private NearestStreamSample FindNearestStreamCore(
        Meter xMeters,
        Meter zMeters,
        Meter maxSearchRadiusMeters,
        long ownL3x,
        long ownL3z,
        StageBL3Container ownCont,
        bool restrictToSameBasin)
    {
        Meter pad = maxSearchRadiusMeters + SearchPadMeters;
        long l3x0 = WorldGrid.WorldToCoordLong(WorldGridLevel.L3, xMeters - pad);
        long l3x1 = WorldGrid.WorldToCoordLong(WorldGridLevel.L3, xMeters + pad);
        long l3z0 = WorldGrid.WorldToCoordLong(WorldGridLevel.L3, zMeters - pad);
        long l3z1 = WorldGrid.WorldToCoordLong(WorldGridLevel.L3, zMeters + pad);

        Fraction maxR = maxSearchRadiusMeters.Meters();
        Fraction bestDistSq = maxR * maxR;
        bool found = false;
        DischargeM3PerSec bestQ = DischargeM3PerSec.Zero;
        SpeedMps bestSpeed = SpeedMps.Zero;
        FroudeNumber bestFroude = FroudeNumber.Zero;
        Meter bestWidth = Meter.Zero;

        for (long l3z = l3z0; l3z <= l3z1; l3z++)
        {
            for (long l3x = l3x0; l3x <= l3x1; l3x++)
            {
                StageBL3Container? cont;
                if (l3x == ownL3x && l3z == ownL3z)
                {
                    cont = ownCont;
                }
                else if (_l3Containers.TryGetValue((l3x, l3z), out cont))
                {
                    if (restrictToSameBasin && cont.SourceBasinId != ownCont.SourceBasinId)
                        continue;
                    TouchAccess(cont);
                }
                else
                {
                    continue;
                }

                StreamReachSegment[] segs = cont.StreamSegments;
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

        if (!found)
            return NearestStreamSample.None;

        return new NearestStreamSample(
            true,
            StageBSubBasinSolver.ClassifyStreamKind(bestQ),
            Meter.Meters(bestDistSq.Sqrt()),
            bestQ,
            bestSpeed,
            bestFroude,
            bestWidth);
    }

    private UnifiedWatershedPartitionResult GetOrBuildCanonicalPartitionForBox(
        Meter minX, Meter maxX, Meter minZ, Meter maxZ)
    {
        Meter loX = Meter.Min(minX, maxX);
        Meter hiX = Meter.Max(minX, maxX);
        Meter loZ = Meter.Min(minZ, maxZ);
        Meter hiZ = Meter.Max(minZ, maxZ);

        long minSx = WorldGrid.WorldToCoordLong(WorldGridLevel.L8, loX);
        long maxSx = WorldGrid.WorldToCoordLong(WorldGridLevel.L8, hiX);
        long minSz = WorldGrid.WorldToCoordLong(WorldGridLevel.L8, loZ);
        long maxSz = WorldGrid.WorldToCoordLong(WorldGridLevel.L8, hiZ);
        return GetOrBuildCanonicalPartition(minSx, maxSx, minSz, maxSz);
    }

    private UnifiedWatershedPartitionResult GetOrBuildCanonicalPartition(
        long minSx, long maxSx, long minSz, long maxSz)
    {
        var key = (minSx, maxSx, minSz, maxSz);
        Lazy<UnifiedWatershedPartitionResult> lazy = _partitionCache.GetOrAdd(
            key,
            k => new Lazy<UnifiedWatershedPartitionResult>(
                () => UnifiedWatershedPartition.PartitionCanonicalL8Sectors(_voronoi, k.MinSx, k.MaxSx, k.MinSz, k.MaxSz),
                LazyThreadSafetyMode.ExecutionAndPublication));
        return lazy.Value;
    }

    private static List<UnifiedSubBasinDescriptor> CollectSubBasinsIntersectingBox(
        UnifiedWatershedPartitionResult partition,
        Meter minX, Meter maxX, Meter minZ, Meter maxZ)
    {
        long l3x0 = WorldGrid.WorldToCoordLong(WorldGridLevel.L3, Meter.Min(minX, maxX));
        long l3x1 = WorldGrid.WorldToCoordLong(WorldGridLevel.L3, Meter.Max(minX, maxX));
        long l3z0 = WorldGrid.WorldToCoordLong(WorldGridLevel.L3, Meter.Min(minZ, maxZ));
        long l3z1 = WorldGrid.WorldToCoordLong(WorldGridLevel.L3, Meter.Max(minZ, maxZ));

        var seen = new HashSet<UnifiedSubBasinId>();
        var list = new List<UnifiedSubBasinDescriptor>();

        for (long l3z = l3z0; l3z <= l3z1; l3z++)
        {
            for (long l3x = l3x0; l3x <= l3x1; l3x++)
            {
                if (partition.TryGetSubBasinAtL3(l3x, l3z, out UnifiedSubBasinDescriptor? desc)
                    && desc is not null
                    && seen.Add(desc.Id))
                {
                    list.Add(desc);
                }
            }
        }

        if (list.Count == 0)
            throw new InvalidOperationException(
                $"Stage B watershed partition did not contain any sub-basins intersecting L3 box [{l3x0}..{l3x1}] x [{l3z0}..{l3z1}].");

        return list;
    }

    private static bool DoesBasinOverlapL3Box(
        UnifiedSubBasinDescriptor desc,
        long minL3x,
        long maxL3x,
        long minL3z,
        long maxL3z)
    {
        if (desc.MaxL3Ix < minL3x || desc.MinL3Ix > maxL3x || desc.MaxL3Iz < minL3z || desc.MinL3Iz > maxL3z)
            return false;

        (long Ix, long Iz)[] cells = desc.InteriorL3Cells;
        if (cells.Length == 0)
            return true;

        for (int i = 0; i < cells.Length; i++)
        {
            (long ix, long iz) = cells[i];
            if (ix >= minL3x && ix <= maxL3x && iz >= minL3z && iz <= maxL3z)
                return true;
        }

        return false;
    }

    private bool EnsureBasinSolved(
        UnifiedWatershedPartitionResult partition,
        UnifiedSubBasinDescriptor desc)
    {
        if (_residentBasins.ContainsKey(desc.Id))
        {
            TouchBasinL3Containers(desc);
            return false;
        }

        SolveSingleBasin(partition, desc, forceResolve: false);
        return true;
    }

    private DischargeM3PerSec SolveSingleBasin(
        UnifiedWatershedPartitionResult partition,
        UnifiedSubBasinDescriptor desc,
        bool forceResolve)
    {
        if (!forceResolve
            && _residentBasins.ContainsKey(desc.Id)
            && _solvedBasinOutflows.TryGetValue(desc.Id, out DischargeM3PerSec existingOutflow))
        {
            TouchBasinL3Containers(desc);
            return existingOutflow;
        }

        var key = (desc.Id, forceResolve);
        Lazy<(DischargeM3PerSec Outflow, bool NewlyCommitted)>? created = null;
        Lazy<(DischargeM3PerSec Outflow, bool NewlyCommitted)> lazy = _inFlightSolves.GetOrAdd(
            key,
            _ =>
            {
                created = new Lazy<(DischargeM3PerSec Outflow, bool NewlyCommitted)>(
                    () =>
                    {
                        DischargeM3PerSec q = ComputeAndRegisterBasin(partition, desc, forceResolve, out bool committed);
                        return (q, committed);
                    },
                    LazyThreadSafetyMode.ExecutionAndPublication);
                return created;
            });
        bool isOwner = ReferenceEquals(lazy, created);
        (DischargeM3PerSec Outflow, bool NewlyCommitted) result;
        try
        {
            result = lazy.Value;
        }
        finally
        {
            if (_inFlightSolves.TryGetValue(key, out Lazy<(DischargeM3PerSec Outflow, bool NewlyCommitted)>? cur)
                && ReferenceEquals(cur, lazy))
                _inFlightSolves.TryRemove(key, out _);
        }

        if (isOwner && result.NewlyCommitted)
            NotifySubBasinCommitted(desc);
        return result.Outflow;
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

    private DischargeM3PerSec ComputeAndRegisterBasin(
        UnifiedWatershedPartitionResult partition,
        UnifiedSubBasinDescriptor desc,
        bool forceResolve,
        out bool newlyCommitted)
    {
        if (!forceResolve
            && _residentBasins.ContainsKey(desc.Id)
            && _solvedBasinOutflows.TryGetValue(desc.Id, out DischargeM3PerSec alreadySolved))
        {
            newlyCommitted = false;
            return alreadySolved;
        }

        var upstreamOutflows = new Dictionary<UnifiedSubBasinId, DischargeM3PerSec>(desc.UpstreamSubBasinIds.Length);
        for (int i = 0; i < desc.UpstreamSubBasinIds.Length; i++)
        {
            UnifiedSubBasinId upId = desc.UpstreamSubBasinIds[i];
            if (_solvedBasinOutflows.TryGetValue(upId, out DischargeM3PerSec solvedUpOutflow)
                && solvedUpOutflow > DischargeM3PerSec.Zero)
            {
                upstreamOutflows[upId] = solvedUpOutflow;
            }
            else if (partition.TryGetSubBasin(upId, out UnifiedSubBasinDescriptor? upDesc)
                && upDesc is not null
                && upDesc.TotalBankfullRunoffM3PerSec > DischargeM3PerSec.Zero)
            {
                upstreamOutflows[upId] = upDesc.TotalBankfullRunoffM3PerSec;
            }
        }

        var input = new StageBSubBasinInput(desc, _voronoi, _geology, _valleyDatumAslMeters, upstreamOutflows);
        IStageBSubBasinCompute gpu = _gpuCompute
            ?? throw new InvalidOperationException("Stage B requires a GPU IStageBSubBasinCompute backend.");
        StageBSubBasinOutput solved = gpu.SolveSubBasin(input);

        // Commit solved L0 (2 m) cells straight into paged L3 (54 m) containers with strict immutability
        // across L8 sector boundaries (TryAdd preserves already-committed L3 containers), record permanent
        // 16 B sub-basin outflow metadata, and let the transient rectangular StageBSubBasinOutput be GC'd!
        List<StageBL3Container> unpacked = StageBL3Container.UnpackFromSubBasinOutput(solved);
        for (int i = 0; i < unpacked.Count; i++)
        {
            StageBL3Container container = unpacked[i];
            _l3Containers.TryAdd((container.L3X, container.L3Z), container);
        }

        DischargeM3PerSec outflow = solved.PourPointBankfullOutflow;
        _solvedBasinOutflows[desc.Id] = outflow;
        _residentBasins[desc.Id] = 1;
        newlyCommitted = true;
        return outflow;
    }

    private bool TryReconstructTransientSubBasinOutput(
        UnifiedSubBasinDescriptor desc,
        DischargeM3PerSec outflow,
        out StageBSubBasinOutput? output)
    {
        (long Ix, long Iz)[] cells = desc.InteriorL3Cells;
        var containers = new List<StageBL3Container>(cells.Length);
        for (int i = 0; i < cells.Length; i++)
        {
            if (!_l3Containers.TryGetValue(cells[i], out StageBL3Container? cont))
            {
                output = null;
                return false;
            }
            TouchAccess(cont);
            containers.Add(cont);
        }

        output = StageBL3Container.ReconstructSubBasinOutput(desc, _valleyDatumAslMeters, outflow, containers);
        return true;
    }

    private void TouchBasinL3Containers(UnifiedSubBasinDescriptor desc)
    {
        long now = Stopwatch.GetTimestamp();
        (long Ix, long Iz)[] cells = desc.InteriorL3Cells;
        for (int i = 0; i < cells.Length; i++)
        {
            if (_l3Containers.TryGetValue(cells[i], out StageBL3Container? cont))
            {
                long prev = Volatile.Read(ref cont.LastAccessTick);
                if (now - prev >= Stopwatch.Frequency)
                    Volatile.Write(ref cont.LastAccessTick, now);
            }
        }
    }

    private void UpdateProtectedIds(
        HashSet<UnifiedSubBasinId> l8Ids,
        HashSet<UnifiedSubBasinId>? upstreamFeederIds)
    {
        int capacity = l8Ids.Count + (upstreamFeederIds?.Count ?? 0);
        var next = new HashSet<UnifiedSubBasinId>(capacity);
        foreach (UnifiedSubBasinId id in l8Ids)
            next.Add(id);
        if (upstreamFeederIds is not null)
        {
            foreach (UnifiedSubBasinId id in upstreamFeederIds)
                next.Add(id);
        }

        lock (_evictLock)
        {
            _protectedIds = next;
        }
    }

    private void TrimCacheIfNeeded(UnifiedSubBasinId? excludeBasinId = null)
    {
        if (_l3Containers.Count <= _maxCachedL3Containers)
            return;

        if (!Monitor.TryEnter(_evictLock))
            return;
        try
        {
            if (_l3Containers.Count <= _maxCachedL3Containers)
                return;

            // Group evictable L3 containers by owning sub-basin so eviction removes whole sub-basins atomically
            // without stranding half-evicted basins or removing permanent _solvedBasinOutflows entries.
            var byBasin = new Dictionary<UnifiedSubBasinId, (List<((long L3x, long L3z) Key, StageBL3Container Container)> Cells, long MaxTick)>();
            foreach (KeyValuePair<(long L3x, long L3z), StageBL3Container> kv in _l3Containers)
            {
                UnifiedSubBasinId basinId = kv.Value.SourceBasinId;
                if (_protectedIds.Contains(basinId) || (excludeBasinId.HasValue && basinId == excludeBasinId.Value))
                    continue;

                long tick = Volatile.Read(ref kv.Value.LastAccessTick);
                if (!byBasin.TryGetValue(basinId, out (List<((long L3x, long L3z) Key, StageBL3Container Container)> Cells, long MaxTick) entry))
                {
                    entry = (new List<((long L3x, long L3z), StageBL3Container)>(16), tick);
                }
                else if (tick > entry.MaxTick)
                {
                    entry.MaxTick = tick;
                }
                entry.Cells.Add((kv.Key, kv.Value));
                byBasin[basinId] = entry;
            }

            if (_l3Containers.Count <= _maxCachedL3Containers || byBasin.Count == 0)
                return;

            var evictableBasins = new List<(UnifiedSubBasinId Id, List<((long L3x, long L3z) Key, StageBL3Container Container)> Cells, long MaxTick)>(byBasin.Count);
            foreach (KeyValuePair<UnifiedSubBasinId, (List<((long L3x, long L3z) Key, StageBL3Container Container)> Cells, long MaxTick)> kv in byBasin)
                evictableBasins.Add((kv.Key, kv.Value.Cells, kv.Value.MaxTick));

            evictableBasins.Sort((a, b) => a.MaxTick.CompareTo(b.MaxTick));

            for (int bi = 0; bi < evictableBasins.Count && _l3Containers.Count > _maxCachedL3Containers; bi++)
            {
                (UnifiedSubBasinId basinId, List<((long L3x, long L3z) Key, StageBL3Container Container)> cells, _) = evictableBasins[bi];
                for (int ci = 0; ci < cells.Count; ci++)
                {
                    ((long L3x, long L3z) key, StageBL3Container evicted) = cells[ci];
                    if (_l3Containers.TryGetValue(key, out StageBL3Container? cur) && ReferenceEquals(cur, evicted))
                        _l3Containers.TryRemove(key, out _);
                }
                _residentBasins.TryRemove(basinId, out _);
                // Intentionally keep _solvedBasinOutflows[basinId] permanent (16 B/basin) so downstream
                // sub-basins always retain consistent conserved inflows.
            }
        }
        finally
        {
            Monitor.Exit(_evictLock);
        }
    }

    [MethodImpl(MethodImplOptions.AggressiveInlining)]
    private static void TouchAccess(StageBL3Container container)
    {
        long now = Stopwatch.GetTimestamp();
        long prev = Volatile.Read(ref container.LastAccessTick);
        if (now - prev >= Stopwatch.Frequency)
            Volatile.Write(ref container.LastAccessTick, now);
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
