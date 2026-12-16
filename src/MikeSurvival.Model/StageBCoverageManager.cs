using System;
using System.Collections.Concurrent;
using System.Collections.Generic;
using System.Diagnostics;
using System.Runtime.CompilerServices;
using System.Threading;
using System.Threading.Tasks;

namespace MikeSurvival.Model;

/// <summary>
/// Queues requests for canonical terrain pages. A request can change scheduling
/// and residency. The complete mapped drainage determines each geological history.
/// Only committed storage pages invoke SubBasinCommitted.
/// </summary>
public sealed partial class StageBCoverageManager : IDisposable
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

    public const int DefaultMaxCachedSubBasins = 64;
    public const int DefaultMaxCachedL3Containers = 131_072;
    private const int BatchFlushThreshold = 4;
    private const long ShutdownWaitSeconds = 5L;

    private static readonly Fraction F0 = Fraction.Zero;
    private static readonly Fraction F1 = Fraction.One;
    private static readonly Fraction F0_5 = Fraction.Of(0.5);

    private enum CoverageRequestKind : byte
    {
        EnqueueL7Coverage = 0,
        EnsureActiveSync = 1,
        EnsureL7Sync = 2,
        StepLazyL7Sync = 3,
    }

    private readonly struct CoverageRequest
    {
        public readonly CoverageRequestKind Kind;
        public readonly Meter XMeters;
        public readonly Meter ZMeters;
        public readonly long L3X;
        public readonly long L3Z;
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
    /// Fired after a survey group publishes its owned 54 m terrain pages.
    /// </summary>
    public event Action<UnifiedSubBasinDescriptor>? SubBasinCommitted;

    // The caller holds a strong reference while it samples a page or
    // builds a routing grid. Eviction only detaches the public index.
    private sealed class Publication
    {
        internal readonly StageBSubBasinOutput Surface;
        internal readonly ConcurrentDictionary<(long X,long Z), StageBL3Container> Pages = new();
        internal long LastUse = Stopwatch.GetTimestamp();
        private readonly StageBCoverageManager _owner;
        internal Publication(StageBSubBasinOutput surface, StageBCoverageManager owner)
        {
            Surface = surface;
            _owner = owner;
        }
        internal void Touch()
        {
            long now = Stopwatch.GetTimestamp();
            if (now - Volatile.Read(ref LastUse) >= Stopwatch.Frequency)
                Volatile.Write(ref LastUse, now);
        }

        internal StageBL3Container Page((long X,long Z) key)
        {
            Touch();
            if (Pages.TryGetValue(key,out var page)) return page;
            page = Surface.ReadPage!(key.X,key.Z,Surface.Basin.Id);
            if (Pages.TryAdd(key,page)) _owner.RetainPage(this,key);
            return page;
        }
    }

    private readonly ConcurrentDictionary<(long L3x,long L3z), Publication> _pages = new();
    private readonly ConcurrentDictionary<UnifiedSubBasinId, Publication> _residentBasins = new();
    private readonly ConcurrentDictionary<UnifiedSubBasinDescriptor, Lazy<Publication>> _inFlightSolves = new();
    private readonly object _solveLock = new();
    private long _residentPageCount;

    internal static bool OwnsPublicPage(UnifiedSubBasinDescriptor owner, long x, long z)
        => WorldGrid.ParentCoord(x,WorldGrid.LevelsL7ToL3)==WorldGrid.ParentCoord(owner.PourPointL3Ix,WorldGrid.LevelsL7ToL3)
        && WorldGrid.ParentCoord(z,WorldGrid.LevelsL7ToL3)==WorldGrid.ParentCoord(owner.PourPointL3Iz,WorldGrid.LevelsL7ToL3);

    private readonly ConcurrentDictionary<(long MinSx, long MaxSx, long MinSz, long MaxSz), Lazy<UnifiedWatershedPartitionResult>> _partitionCache = new();

    private readonly object _evictLock = new();
    private HashSet<UnifiedSubBasinId> _protectedIds = new();

    // Strict FIFO coverage queue drained sequentially by a dedicated StageB-L7 background thread with automatic flush-batching.
    private readonly object _queueLock = new();
    private readonly Queue<CoverageRequest> _solveQueue = new();
    private Thread? _workerThread;
    private bool _workerStarted;
    private bool _drainRunning;
    private bool _hasLastEnqueued;
    private (long L3x, long L3z) _lastEnqueuedL3;
    private int _cancelGeneration;
    private int _activeDrainCancelGen;
    private int _disposed;

    // Live coverage telemetry (strictly int / bool / StageBCoverageStatus, zero bare float/double).
    private readonly object _statusLock = new();
    private StageBCoverageStatus _latestStatus;
    private int _l7ExpansionAtSteadyState;

    public int CachedSubBasinCount => _residentBasins.Count;
    public int CachedL3ContainerCount => _pages.Count;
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
        _maxCachedSubBasins = Math.Max(1, maxCachedSubBasins);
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

    /// <summary>Read an owned core page without starting a geological solve.</summary>
    public bool TryGetL3Container(long l3x, long l3z, out StageBL3Container? container)
    {
        if (TryReadPage((l3x,l3z),out var page))
        {
            container = page;
            return true;
        }
        container = null;
        return false;
    }

    private bool TryReadPage((long X,long Z) key, out StageBL3Container page)
    {
        if (_pages.TryGetValue(key,out var owner)
            && _residentBasins.TryGetValue(owner.Surface.Basin.Id,out var live)
            && ReferenceEquals(owner,live))
        {
            page=owner.Page(key);
            return true;
        }
        page=null!;
        return false;
    }

    /// <summary>Non-blocking O(1) lookup of exact carved Stage B surface elevation and regolith at a global L0 (2 m) cell.</summary>
    [MethodImpl(MethodImplOptions.AggressiveInlining)]
    public bool TrySampleCarved2mCell(long globalL0X, long globalL0Z, out Meter surfLocalM, out Meter regolithM)
    {
        long l3x = WorldGrid.ParentCoord(globalL0X, 3);
        long l3z = WorldGrid.ParentCoord(globalL0Z, 3);
        if (TryReadPage((l3x, l3z), out StageBL3Container? container))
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
        if (_residentBasins.TryGetValue(id, out var owner))
        {
            output=Reconstruct(owner);
            return true;
        }
        output=null;
        return false;
    }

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

    /// <summary>Solve the complete drainage at the requested point through the FIFO queue.</summary>
    public StageBCoverageStatus EnsureActiveSubBasinAround(Meter xMeters, Meter zMeters)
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
                CoverageRequestKind.EnsureActiveSync,
                xMeters,
                zMeters,
                l3x,
                l3z,
                maxLazySubBasins: 0,
                cancelGeneration: reqCancelGen,
                done: tcs));
            _hasLastEnqueued = true;
            _lastEnqueuedL3 = (l3x, l3z);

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
    /// Solve all watersheds in the fixed L7 sector, starting with the requested one.
    /// </summary>
    public StageBCoverageStatus EnsureL7CoverageAround(
        Meter xMeters,
        Meter zMeters,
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
                CoverageRequestKind.EnsureL7Sync,
                xMeters,
                zMeters,
                l3x,
                l3z,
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
    /// Non-blocking fire-and-forget enqueue onto the strict FIFO Stage B L7 coverage queue for live play.
    /// Deduplicates consecutive identical L3 positions, automatically flush-batches when &gt;= 4 items are
    /// pending (taking the union of newly exposed L7 sub-basins in arrival order), and
    /// advances remaining L7 coverage smoothly after every flush.
    /// </summary>
    public void EnqueueL7CoverageAround(
        Meter xMeters,
        Meter zMeters)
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
                && _lastEnqueuedL3 == l3Pos)
            {
                return;
            }

            int reqCancelGen = Volatile.Read(ref _cancelGeneration);
            _solveQueue.Enqueue(new CoverageRequest(
                CoverageRequestKind.EnqueueL7Coverage,
                xMeters,
                zMeters,
                l3x,
                l3z,
                maxLazySubBasins: 1,
                cancelGeneration: reqCancelGen,
                done: null));
            _hasLastEnqueued = true;
            _lastEnqueuedL3 = l3Pos;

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
            Name = "StageB-L7",
        };
        _workerThread.Start();
    }

    private void StageBBackgroundWorkerLoop()
    {
        while (true)
        {
            NeighborhoodFocus? focus = null;
            lock (_queueLock)
            {
                while (Volatile.Read(ref _disposed) == 0 &&
                       (_drainRunning || (_solveQueue.Count == 0 && (!_pendingNeighborhood || _urgent.Count!=0))))
                    Monitor.Wait(_queueLock);

                if (Volatile.Read(ref _disposed) != 0)
                {
                    Monitor.PulseAll(_queueLock);
                    return;
                }

                _drainRunning = true;
                _activeDrainCancelGen = _cancelGeneration;
                if (_solveQueue.Count == 0)
                {
                    focus = _focus;
                    _pendingNeighborhood = false;
                }
            }

            if (focus == null) DrainCoverageQueueLoop(stopAfter: null);
            else RunNeighborhoodTurn(focus);
        }
    }

    /// <summary>
    /// Advance bounded coverage of the fixed L7 sector containing the requested point.
    /// </summary>
    public StageBCoverageStatus StepLazyL7Expansion(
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
                CoverageRequestKind.StepLazyL7Sync,
                xMeters,
                zMeters,
                l3x,
                l3z,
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
            _focus = null;
            _pendingNeighborhood = false;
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
        lock (_evictLock)
        {
            _residentBasins.Clear();
            _pages.Clear();
            _residentPageCount=0;
            _hotPages.Clear();
        }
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
                // consecutive background and active watershed coverage requests into a single union flush in arrival order.
                bool batchable = first.Kind == CoverageRequestKind.EnqueueL7Coverage
                    || first.Kind == CoverageRequestKind.EnsureActiveSync;
                if (batchable && remainingAfterFirst >= BatchFlushThreshold - 1)
                {
                    lock (_queueLock)
                    {
                        while (_solveQueue.Count > 0 && !IsGenerationCancelled(batchCancelGen))
                        {
                            CoverageRequest next = _solveQueue.Peek();
                            if (next.CancelGeneration != batchCancelGen
                                || (next.Kind != CoverageRequestKind.EnqueueL7Coverage
                                    && next.Kind != CoverageRequestKind.EnsureActiveSync))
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
                    if (first.Kind == CoverageRequestKind.EnsureL7Sync)
                    {
                        batchStatus = StepLazyL7ExpansionCore(
                            first.XMeters,
                            first.ZMeters,
                            int.MaxValue,
                            checkCancel: false,
                            cancelGeneration: batchCancelGen,
                            progressCallback: first.ProgressCallback);
                    }
                    else if (first.Kind == CoverageRequestKind.StepLazyL7Sync)
                    {
                        batchStatus = StepLazyL7ExpansionCore(
                            first.XMeters,
                            first.ZMeters,
                            first.MaxLazySubBasins,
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
        bool stepLazyL7AfterFlush = false;
        for (int bi = 0; bi < batch.Count; bi++)
        {
            if (batch[bi].Done is not null)
                isBackgroundOnly = false;
            if (batch[bi].Kind == CoverageRequestKind.EnqueueL7Coverage)
                stepLazyL7AfterFlush = true;
        }

        var unionById = new Dictionary<UnifiedSubBasinId, (UnifiedWatershedPartitionResult Partition, UnifiedSubBasinDescriptor Desc)>(16);
        var arrivalOrder = new List<UnifiedSubBasinId>(16);

        for (int bi = 0; bi < batch.Count; bi++)
        {
            if (isBackgroundOnly && IsGenerationCancelled(cancelGeneration))
                return LatestStatus;

            var req = batch[bi];
            _voronoi.EnsureL8CoverageAround(req.XMeters, req.ZMeters);
            var partition = GetCanonicalSurvey(req.L3X, req.L3Z);
            if (!partition.TryGetSubBasinAtL3(req.L3X, req.L3Z, out var active) || active is null)
                throw new InvalidOperationException($"No watershed for core page ({req.L3X},{req.L3Z}).");
            if (unionById.TryAdd(active.Id, (partition, active)))
                arrivalOrder.Add(active.Id);
            if (bi == batch.Count - 1) ProtectSector(partition);
        }

        foreach (var id in arrivalOrder)
        {
            if (isBackgroundOnly && IsGenerationCancelled(cancelGeneration))
                break;
            var entry = unionById[id];
            EnsureBasinSolved(entry.Partition, entry.Desc);
        }

        CoverageRequest lastReq = batch[batch.Count - 1];
        return StepLazyL7ExpansionCore(
            lastReq.XMeters,
            lastReq.ZMeters,
            maxSubBasinsPerCall: stepLazyL7AfterFlush && !IsGenerationCancelled(cancelGeneration) ? 1 : 0,
            checkCancel: isBackgroundOnly,
            cancelGeneration: cancelGeneration,
            progressCallback: null);
    }

    private UnifiedWatershedPartitionResult BuildL7PartitionAndPriorityOrder(
        Meter xMeters,
        Meter zMeters,
        out List<UnifiedSubBasinDescriptor> orderedL7SubBasins,
        out UnifiedSubBasinDescriptor activeSubBasin)
    {
        long x=WorldGrid.WorldToCoordLong(WorldGridLevel.L3,xMeters);
        long z=WorldGrid.WorldToCoordLong(WorldGridLevel.L3,zMeters);
        var partition=GetCanonicalSurvey(x,z);
        if (!partition.TryGetSubBasinAtL3(x,z,out var current) || current is null)
            throw new InvalidOperationException($"No core watershed for ({x},{z}).");
        activeSubBasin=current;
        var order=new List<UnifiedSubBasinDescriptor>(partition.SubBasins);
        order.Sort((a,b) =>
        {
            if (a.Id==b.Id) return 0;
            if (a.Id==current.Id) return -1;
            if (b.Id==current.Id) return 1;
            Fraction da=DistanceSqToBasinCenter(a,xMeters,zMeters);
            Fraction db=DistanceSqToBasinCenter(b,xMeters,zMeters);
            return da==db ? a.Id.CompareTo(b.Id) : da<db ? -1 : 1;
        });
        orderedL7SubBasins=order;
        return partition;
    }

    private StageBCoverageStatus StepLazyL7ExpansionCore(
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
        ProtectSector(partition);
        int solvedThisCall = 0;
        if (maxSubBasinsPerCall > 0)
        {
            int alreadySolvedCount = 0;
            if (progressCallback is not null)
            {
                for (int i = 0; i < targetCount; i++)
                {
                    if (_residentBasins.ContainsKey(orderedL7[i].Id))
                        alreadySolvedCount++;
                }
                progressCallback(alreadySolvedCount, targetCount);
            }

            for (int i = 0; i < targetCount && solvedThisCall < maxSubBasinsPerCall; i++)
            {
                if (checkCancel && IsGenerationCancelled(cancelGeneration))
                    break;
                if (EnsureBasinSolved(partition, orderedL7[i]))
                {
                    solvedThisCall++;
                    progressCallback?.Invoke(alreadySolvedCount + solvedThisCall, targetCount);
                }
            }

        }
        TrimCacheIfNeeded();

        int solvedL7 = 0;
        for (int i = 0; i < targetCount; i++)
        {
            if (_residentBasins.ContainsKey(orderedL7[i].Id))
                solvedL7++;
        }

        var status = new StageBCoverageStatus(
            _residentBasins.ContainsKey(activeBasin.Id), solvedL7, targetCount, solvedThisCall);
        bool atSteadyState = status.IsL7Complete;
        Volatile.Write(ref _l7ExpansionAtSteadyState, atSteadyState ? 1 : 0);

        lock (_statusLock)
            _latestStatus = status;

        return status;
    }

    /// <summary>
    /// O(1) lookup or on-demand solve of the paged L3 (54 m) Stage B container at (<paramref name="l3x"/>, <paramref name="l3z"/>).
    /// </summary>
    public StageBL3Container GetOrSolveL3Container(long l3x, long l3z)
    {
        if (TryReadPage((l3x, l3z), out StageBL3Container? cached))
        {
            TouchAccess(cached);
            return cached;
        }
        if (ReferenceEquals(_publishedReader, this))
            throw new PageRequiredException(l3x, l3z);

        UnifiedWatershedPartitionResult partition = GetCanonicalSurvey(l3x,l3z);

        if (!partition.TryGetSubBasinAtL3(l3x, l3z, out UnifiedSubBasinDescriptor? target) || target is null)
            throw new InvalidOperationException($"Stage B watershed partition did not contain a sub-basin for L3 cell ({l3x}, {l3z}).");

        var publication=Publish(partition,target,out _);
        var page=publication.Page((l3x,l3z));
        TrimCacheIfNeeded(target.Id);
        return page;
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
        UnifiedWatershedPartitionResult partition = GetCanonicalSurvey(l3x,l3z);

        if (!partition.TryGetSubBasinAtL3(l3x, l3z, out UnifiedSubBasinDescriptor? target) || target is null)
            throw new InvalidOperationException($"Stage B watershed partition did not contain a sub-basin for L3 cell ({l3x}, {l3z}).");

        var owner=Publish(partition,target,out _);
        TrimCacheIfNeeded(target.Id);
        return Reconstruct(owner);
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
    /// Non-solving bilinear lookup. A partial stencil has no published value.
    /// </summary>
    [MethodImpl(MethodImplOptions.AggressiveInlining)]
    private bool TryResolveBilinearStencilSolvedOnly(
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

        if (lx0 < StageBL3Container.SideL0 - 1 && lz0 < StageBL3Container.SideL0 - 1)
        {
            if (!TryReadPage((l3x0, l3z0), out StageBL3Container? cont))
            {
                c00 = c10 = c01 = c11 = null!;
                i00 = i10 = i01 = i11 = 0;
                return false;
            }
            TouchAccess(cont);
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
        if (!TryReadPage((ownL3x, ownL3z), out StageBL3Container? ownCont))
        {
            c00 = c10 = c01 = c11 = null!;
            i00 = i10 = i01 = i11 = 0;
            return false;
        }
        TouchAccess(ownCont);

        long l3x1 = lx0 < StageBL3Container.SideL0 - 1 ? l3x0 : l3x0 + 1L;
        int lx1 = lx0 < StageBL3Container.SideL0 - 1 ? lx0 + 1 : 0;
        long l3z1 = lz0 < StageBL3Container.SideL0 - 1 ? l3z0 : l3z0 + 1L;
        int lz1 = lz0 < StageBL3Container.SideL0 - 1 ? lz0 + 1 : 0;

        bool complete = true;
        if (w00 > F0) complete &= ResolveBorderCornerSolvedOnly(ownCont, ownL3x, ownL3z, l3x0, l3z0, lx0, lz0, out c00, out i00);
        else ClampCornerToOwn(ownCont, ownL3x, ownL3z, l3x0, l3z0, lx0, lz0, out c00, out i00);

        if (w10 > F0) complete &= ResolveBorderCornerSolvedOnly(ownCont, ownL3x, ownL3z, l3x1, l3z0, lx1, lz0, out c10, out i10);
        else ClampCornerToOwn(ownCont, ownL3x, ownL3z, l3x1, l3z0, lx1, lz0, out c10, out i10);

        if (w01 > F0) complete &= ResolveBorderCornerSolvedOnly(ownCont, ownL3x, ownL3z, l3x0, l3z1, lx0, lz1, out c01, out i01);
        else ClampCornerToOwn(ownCont, ownL3x, ownL3z, l3x0, l3z1, lx0, lz1, out c01, out i01);

        if (w11 > F0) complete &= ResolveBorderCornerSolvedOnly(ownCont, ownL3x, ownL3z, l3x1, l3z1, lx1, lz1, out c11, out i11);
        else ClampCornerToOwn(ownCont, ownL3x, ownL3z, l3x1, l3z1, lx1, lz1, out c11, out i11);

        return complete;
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
    private bool ResolveBorderCornerSolvedOnly(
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
            return true;
        }

        if (TryReadPage((cornerL3x, cornerL3z), out StageBL3Container? nbCont))
        {
            TouchAccess(nbCont);
            cont = nbCont;
            localIdx = cornerLz * StageBL3Container.SideL0 + cornerLx;
            return true;
        }

        cont = ownCont;
        localIdx = 0;
        return false;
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
        return Meter.Max(-_valleyDatumAslMeters, Meter.Meters(z) + RefinedBed.SamplePages(c00, i00, c10, i10, c01, i01, c11, i11, w10+w11, w01+w11).SurfaceMeters);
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

        BedDeparture fine = RefinedBed.SamplePages(c00, i00, c10, i10, c01, i01, c11, i11, w10+w11, w01+w11);
        regolithThicknessMeters = Meter.Max(Meter.Zero, Meter.Meters(reg) + fine.SoilMeters);
        bedrockElevLocalMeters = Meter.Max(-_valleyDatumAslMeters, Meter.Meters(bed+reg) + fine.SurfaceMeters - regolithThicknessMeters);
        baseGrainD50Meters = Meter.Max(StageBPhysicsConstants.MinD50Meters, Meter.Meters(d50));
        bedrockErodibilityFrac = Fraction.Max(F0, erod);
        fractureWeaknessFrac = fracW.Limit01();
    }

    public LocalFluvialSample SampleAt(
        Meter xMeters,
        Meter zMeters,
        bool includeGeology)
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
            includeGeology);
    }

    /// <summary>
    /// Non-solving read-only Stage B sample for already-committed L3 cells. Returns false if the owning
    /// L3 cell has not been solved yet, and never triggers nested Stage B solves across sub-basin borders.
    /// </summary>
    public bool TrySampleSolvedAt(
        Meter xMeters,
        Meter zMeters,
        bool includeGeology,
        out LocalFluvialSample sample)
    {
        if (!TryResolveBilinearStencilSolvedOnly(
                xMeters, zMeters,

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
            includeGeology);
        return true;
    }

    private LocalFluvialSample EvaluateSampleFromStencil(
        StageBL3Container c00, int i00,
        StageBL3Container c10, int i10,
        StageBL3Container c01, int i01,
        StageBL3Container c11, int i11,
        Fraction w00, Fraction w10, Fraction w01, Fraction w11,
        bool includeGeology)
    {

        BedDeparture fine = RefinedBed.SamplePages(c00, i00, c10, i10, c01, i01, c11, i11, w10+w11, w01+w11);
        Meter minLocalSeaLevel = -_valleyDatumAslMeters;
        Meter zSurf = Meter.Max(
            minLocalSeaLevel,
            Meter.Meters(
                c00.SurfaceElevLocalMeters[i00].Meters() * w00
              + c10.SurfaceElevLocalMeters[i10].Meters() * w10
              + c01.SurfaceElevLocalMeters[i01].Meters() * w01
              + c11.SurfaceElevLocalMeters[i11].Meters() * w11) + fine.SurfaceMeters);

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
              + c11.RegolithDepthMeters[i11].Meters() * w11) + fine.SoilMeters);
            bed = Meter.Max(minLocalSeaLevel, zSurf - reg);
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

        Meter carve = Meter.Max(Meter.Zero, Meter.Meters(
            c00.BedCarveMeters[i00].Meters() * w00
          + c10.BedCarveMeters[i10].Meters() * w10
          + c01.BedCarveMeters[i01].Meters() * w01
          + c11.BedCarveMeters[i11].Meters() * w11) - fine.SurfaceMeters);
        return new LocalFluvialSample(zSurf, reg, bed, carve, d50, erod, fracW);
    }

    /// <summary>One observer-independent flow survey for the L7 sector owning this 54 m cell.</summary>
    public UnifiedWatershedPartitionResult GetCanonicalSurvey(long l3x, long l3z)
    {
        long sx = WorldGrid.ParentCoord(l3x, WorldGrid.LevelsL7ToL3);
        long sz = WorldGrid.ParentCoord(l3z, WorldGrid.LevelsL7ToL3);
        return GetOrBuildCanonicalPartition(sx, sx, sz, sz);
    }

    private UnifiedWatershedPartitionResult GetOrBuildCanonicalPartition(
        long minSx, long maxSx, long minSz, long maxSz)
    {
        var key = (minSx, maxSx, minSz, maxSz);
        Lazy<UnifiedWatershedPartitionResult> lazy = _partitionCache.GetOrAdd(
            key,
            k => new Lazy<UnifiedWatershedPartitionResult>(
                () => UnifiedWatershedPartition.PartitionCanonicalL7Sectors(_voronoi, k.MinSx, k.MaxSx, k.MinSz, k.MaxSz),
                LazyThreadSafetyMode.ExecutionAndPublication));
        return lazy.Value;
    }

    private bool EnsureBasinSolved(UnifiedWatershedPartitionResult partition,UnifiedSubBasinDescriptor desc)
    {
        Publish(partition,desc,out bool changed);
        return changed;
    }

    private Publication Publish(UnifiedWatershedPartitionResult partition,UnifiedSubBasinDescriptor desc,out bool changed)
    {
        if (_residentBasins.TryGetValue(desc.Id,out var present) && ReferenceEquals(present.Surface.Basin,desc))
        {
            changed=false;
            present.Touch();
            return present;
        }
        lock (_queueLock)
        {
            _urgent.TryGetValue(desc.Id,out int count);
            _urgent[desc.Id]=count+1;
            Monitor.PulseAll(_queueLock);
        }
        try
        {
            while (true)
            {
                try { return PublishCore(partition,desc,out changed,null); }
                catch (PreemptedException) { }
                if (Volatile.Read(ref _disposed)!=0) throw new ObjectDisposedException(nameof(StageBCoverageManager));
            }
        }
        finally
        {
            lock (_queueLock)
            {
                if (--_urgent[desc.Id]==0) _urgent.Remove(desc.Id);
                Monitor.PulseAll(_queueLock);
            }
        }
    }

    private Publication PublishCore(UnifiedWatershedPartitionResult partition,UnifiedSubBasinDescriptor desc,
        out bool changed,Func<bool>? backgroundPending)
    {
        if (Volatile.Read(ref _disposed) != 0)
            throw new ObjectDisposedException(nameof(StageBCoverageManager));
        if (!partition.TryGetSubBasin(desc.Id,out var canonical) || !ReferenceEquals(desc,canonical))
            throw new ArgumentException("Only this world's complete canonical watershed can publish terrain.",nameof(desc));
        if (_residentBasins.TryGetValue(desc.Id,out var hit))
        {
            if (!ReferenceEquals(hit.Surface.Basin,desc))
                throw new InvalidOperationException("The outlet has conflicting terrain surveys.");
            hit.Touch();
            changed=false;
            return hit;
        }
        bool installed=false;
        var created=new Lazy<Publication>(() =>
        {
            lock (_solveLock)
            {
                if (_residentBasins.TryGetValue(desc.Id,out var ready)) return ready;
                var backend=_gpuCompute ?? throw new InvalidOperationException(
                    "Geological evolution requires the attached GPU backend.");
                StageBSubBasinOutput solved;
                Volatile.Write(ref _inProgress,desc.Id.Value);
                Interlocked.Increment(ref _initiated);
                try
                {
                    solved=backend.SolveSubBasin(new StageBSubBasinInput(desc,_voronoi,_geology,_valleyDatumAslMeters)
                        { PublishPages=true, MapPublishedFields=true, BackgroundPending=backgroundPending });
                }
                finally { Volatile.Write(ref _inProgress,0L); }
                if (solved.ReadPage==null || !ReferenceEquals(solved.Basin,desc))
                    throw new InvalidOperationException("No matching compact geological surface was returned.");
                var owner=new Publication(solved,this);
                lock (_evictLock)
                {
                    if (Volatile.Read(ref _disposed) != 0)
                        throw new ObjectDisposedException(nameof(StageBCoverageManager));
                    foreach (var key in desc.InteriorL3Cells)
                        if (OwnsPublicPage(desc,key.Ix,key.Iz)) _pages[key]=owner;
                    _residentPageCount+=desc.InteriorL3Cells.Length;
                    _residentBasins[desc.Id]=owner;
                    Interlocked.Increment(ref _published);
                }
                installed=true;
                return owner;
            }
        }, LazyThreadSafetyMode.ExecutionAndPublication);
        var pending=_inFlightSolves.GetOrAdd(desc,created);
        Publication publication;
        try { publication=pending.Value; }
        catch (StageBDeferredException) when (backgroundPending==null && !ReferenceEquals(pending,created))
        {
            // A joined speculative job was already releasing its workspace.
            // Retry at foreground priority. Never suppress a foreground failure.
            throw new PreemptedException();
        }
        finally
        {
            // Remove this exact entry after completion, including when a
            // foreground joiner observes an interruption before the producer.
            ((ICollection<KeyValuePair<UnifiedSubBasinDescriptor,Lazy<Publication>>>)_inFlightSolves)
                .Remove(new KeyValuePair<UnifiedSubBasinDescriptor,Lazy<Publication>>(desc,pending));
        }
        changed=ReferenceEquals(created,pending) && installed;
        if (changed) NotifySubBasinCommitted(desc);
        return publication;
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

    public StageBSubBasinOutput GetWatershedSurface(UnifiedSubBasinDescriptor domain)
    {
        var survey=GetCanonicalSurvey(domain.PourPointL3Ix,domain.PourPointL3Iz);
        var publication=Publish(survey,domain,out _);
        TrimCacheIfNeeded(domain.Id);
        return publication.Surface;
    }

    // Dense rectangles are an explicit diagnostic request only. Reconstruct
    // even private upstream pages from the original backing, never a neighbor.
    private StageBSubBasinOutput Reconstruct(Publication owner)
    {
        owner.Touch();
        var solved=owner.Surface;
        var desc=solved.Basin;
        var pages=new StageBL3Container[desc.InteriorL3Cells.Length];
        Parallel.For(0,pages.Length,i=>
        {
            var (x,z)=desc.InteriorL3Cells[i];
            pages[i]=solved.ReadPage!(x,z,desc.Id);
        });
        var result=StageBL3Container.ReconstructSubBasinOutput(desc,_valleyDatumAslMeters,
            solved.PourPointBankfullOutflow,pages);
        result.BedDiagnostics=solved.BedDiagnostics;
        return result;
    }

    private void ProtectSector(UnifiedWatershedPartitionResult partition)
    {
        var active = new HashSet<UnifiedSubBasinId>();
        foreach (var basin in partition.SubBasins) active.Add(basin.Id);
        lock (_evictLock) _protectedIds = active;
    }

    private void TrimCacheIfNeeded(UnifiedSubBasinId? excludeBasinId = null)
    {
        bool OverBudget() => Volatile.Read(ref _residentPageCount)>_maxCachedL3Containers
            || _residentBasins.Count>_maxCachedSubBasins;
        if (!OverBudget()) return;
        lock (_evictLock)
        {
            var candidates=new List<(long LastUse, Publication Owner)>();
            foreach (var entry in _residentBasins)
                if (!_protectedIds.Contains(entry.Key) && !InNeighborhood(entry.Value.Surface.Basin)
                    && (!excludeBasinId.HasValue || entry.Key!=excludeBasinId.Value))
                    candidates.Add((Volatile.Read(ref entry.Value.LastUse),entry.Value));
            candidates.Sort((a,b)=>a.LastUse.CompareTo(b.LastUse));
            foreach (var (_,publication) in candidates)
            {
                if (!OverBudget()) break;
                var desc=publication.Surface.Basin;
                _residentBasins.TryRemove(desc.Id,out _);
                _residentPageCount-=desc.InteriorL3Cells.Length;
                foreach (var key in desc.InteriorL3Cells)
                    if (OwnsPublicPage(desc,key.Ix,key.Iz)) _pages.TryRemove(key,out _);
            }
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
