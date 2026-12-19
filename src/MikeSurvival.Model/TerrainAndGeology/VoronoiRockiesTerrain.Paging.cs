using System;
using System.Collections.Generic;
using System.Runtime.CompilerServices;
using System.Runtime.ExceptionServices;
using System.Threading;
using System.Threading.Tasks;

namespace MikeSurvival.Model;

public sealed partial class VoronoiRockiesTerrain
{
    // --- FIFO Solve Queue & Dedicated StageA-L9 Worker State Machine ---

    private readonly object _queueLock = new();
    private readonly Queue<SolveRequest> _solveQueue = new();
    private readonly HashSet<(long X, long Z)> _solvedDomains = new(); // Owned by single solve consumer.
    private Thread? _workerThread;
    private bool _workerStarted;
    private bool _drainRunning;
    private volatile bool _stopRequested;
    private bool _hasLastEnqueued;
    private (long MinIx, long MaxIx, long MinIz, long MaxIz) _lastEnqueuedL3Box;
    private ExceptionDispatchInfo? _backgroundFault;

    /// <summary>Current number of pending items waiting in the strict FIFO Stage A solve queue.</summary>
    public int PendingSolveQueueCount
    {
        get
        {
            lock (_queueLock)
                return _solveQueue.Count;
        }
    }

    /// <summary>Rethrows any unhandled exception captured on the fire-and-forget Stage A background worker.</summary>
    public void ThrowIfBackgroundFaulted()
        => Interlocked.Exchange(ref _backgroundFault, null)?.Throw();

    private void EnsurePointCoverage(Meter xMeters, Meter zMeters)
        => EnsureRegionSolved(xMeters, xMeters, zMeters, zMeters);

    /// <summary>
    /// Ensures every L3 Voronoi node and L2 (18 m) C1 Catmull-Rom stencil covering
    /// [<paramref name="minXMeters"/>, <paramref name="maxXMeters"/>] x
    /// [<paramref name="minZMeters"/>, <paramref name="maxZMeters"/>] is solved and permanently frozen.
    /// Executes sequentially through the strict FIFO solve queue and waits for completion.
    /// </summary>
    public void EnsureRegionSolved(Meter minXMeters, Meter maxXMeters, Meter minZMeters, Meter maxZMeters)
    {
        ThrowIfBackgroundFaulted();
        ComputeRequiredGridBounds(
            minXMeters, maxXMeters, minZMeters, maxZMeters,
            out long reqL2MinX, out long reqL2MaxX, out long reqL2MinZ, out long reqL2MaxZ,
            out long reqL3MinIx, out long reqL3MaxIx, out long reqL3MinIz, out long reqL3MaxIz);

        // Lock-free early exit when the entire requested L2 Catmull-Rom range is already 100% frozen.
        if (AreAllL2SamplesFrozen(reqL2MinX, reqL2MaxX, reqL2MinZ, reqL2MaxZ))
            return;

        TaskCompletionSource<bool> tcs;
        bool runHere;
        lock (_queueLock)
        {
            if (_stopRequested)
                throw new ObjectDisposedException(nameof(VoronoiRockiesTerrain));

            if (AreAllL2SamplesFrozen(reqL2MinX, reqL2MaxX, reqL2MinZ, reqL2MaxZ))
                return;

            tcs = new TaskCompletionSource<bool>(TaskCreationOptions.RunContinuationsAsynchronously);
            _solveQueue.Enqueue(new SolveRequest(
                reqL2MinX, reqL2MaxX, reqL2MinZ, reqL2MaxZ,
                reqL3MinIx, reqL3MaxIx, reqL3MinIz, reqL3MaxIz,
                tcs));
            _hasLastEnqueued = true;
            _lastEnqueuedL3Box = (reqL3MinIx, reqL3MaxIx, reqL3MinIz, reqL3MaxIz);

            if (_workerStarted)
            {
                runHere = false;
                Monitor.PulseAll(_queueLock);
            }
            else if (!_drainRunning)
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
            DrainSolveQueueLoop(stopAfter: tcs);

        tcs.Task.GetAwaiter().GetResult();
    }

    /// <summary>
    /// Non-blocking fire-and-forget enqueue onto the strict FIFO Stage A solve queue for live walking.
    /// Deduplicates consecutive identical L3 bounding boxes and wakes the dedicated <c>StageA-L9</c>
    /// background worker thread.
    /// </summary>
    public void EnqueueRegionSolved(Meter minXMeters, Meter maxXMeters, Meter minZMeters, Meter maxZMeters)
    {
        ThrowIfBackgroundFaulted();
        ComputeRequiredGridBounds(
            minXMeters, maxXMeters, minZMeters, maxZMeters,
            out long reqL2MinX, out long reqL2MaxX, out long reqL2MinZ, out long reqL2MaxZ,
            out long reqL3MinIx, out long reqL3MaxIx, out long reqL3MinIz, out long reqL3MaxIz);

        if (AreAllL2SamplesFrozen(reqL2MinX, reqL2MaxX, reqL2MinZ, reqL2MaxZ))
            return;

        lock (_queueLock)
        {
            if (_stopRequested)
                return;
            if (AreAllL2SamplesFrozen(reqL2MinX, reqL2MaxX, reqL2MinZ, reqL2MaxZ))
                return;

            var l3Box = (reqL3MinIx, reqL3MaxIx, reqL3MinIz, reqL3MaxIz);
            if (_solveQueue.Count > 0 && _hasLastEnqueued && _lastEnqueuedL3Box == l3Box)
                return;

            _solveQueue.Enqueue(new SolveRequest(
                reqL2MinX, reqL2MaxX, reqL2MinZ, reqL2MaxZ,
                reqL3MinIx, reqL3MaxIx, reqL3MinIz, reqL3MaxIz,
                done: null));
            _hasLastEnqueued = true;
            _lastEnqueuedL3Box = l3Box;

            EnsureStageAWorkerStartedLocked();
            Monitor.PulseAll(_queueLock);
        }
    }

    private void EnsureStageAWorkerStartedLocked()
    {
        if (_workerStarted || _stopRequested)
            return;
        _workerStarted = true;
        _workerThread = new Thread(StageABackgroundWorkerLoop)
        {
            IsBackground = true,
            Priority = ThreadPriority.BelowNormal,
            Name = "StageA-L9",
        };
        _workerThread.Start();
    }

    private void StageABackgroundWorkerLoop()
    {
        while (true)
        {
            bool stopping;
            List<TaskCompletionSource<bool>>? cancelledWaiters = null;
            lock (_queueLock)
            {
                while (!_stopRequested && (_solveQueue.Count == 0 || _drainRunning))
                {
                    Monitor.Wait(_queueLock);
                }

                stopping = _stopRequested;
                if (stopping)
                {
                    DrainAndCollectQueueWaitersLocked(ref cancelledWaiters);
                    _hasLastEnqueued = false;
                    Monitor.PulseAll(_queueLock);
                }
                else
                {
                    _drainRunning = true;
                }
            }

            if (stopping)
            {
                CancelCollectedWaiters(cancelledWaiters);
                return;
            }

            DrainSolveQueueLoop(stopAfter: null);
        }
    }

    /// <summary>Stops and joins the dedicated <c>StageA-L9</c> background worker thread cleanly.</summary>
    public void Dispose()
    {
        Thread? worker;
        List<TaskCompletionSource<bool>>? cancelledWaiters = null;
        lock (_queueLock)
        {
            _stopRequested = true;
            DrainAndCollectQueueWaitersLocked(ref cancelledWaiters);
            _hasLastEnqueued = false;
            worker = _workerThread;
            Monitor.PulseAll(_queueLock);
        }

        CancelCollectedWaiters(cancelledWaiters);

        if (worker is not null && worker.IsAlive && Thread.CurrentThread != worker)
            worker.Join(TimeSpan.FromMilliseconds(5000));
    }

    private void DrainAndCollectQueueWaitersLocked(ref List<TaskCompletionSource<bool>>? cancelledWaiters)
    {
        while (_solveQueue.Count > 0)
        {
            TaskCompletionSource<bool>? done = _solveQueue.Dequeue().Done;
            if (done is not null)
            {
                cancelledWaiters ??= new List<TaskCompletionSource<bool>>();
                cancelledWaiters.Add(done);
            }
        }
    }

    private static void CancelCollectedWaiters(List<TaskCompletionSource<bool>>? cancelledWaiters)
    {
        if (cancelledWaiters is null)
            return;
        for (int i = 0; i < cancelledWaiters.Count; i++)
            cancelledWaiters[i].TrySetCanceled();
    }

    private bool TryDequeueNextRequestLocked(
        out SolveRequest request,
        ref List<TaskCompletionSource<bool>>? cancelledWaiters)
    {
        if (_stopRequested)
        {
            DrainAndCollectQueueWaitersLocked(ref cancelledWaiters);
            _drainRunning = false;
            _hasLastEnqueued = false;
            Monitor.PulseAll(_queueLock);
            request = default;
            return false;
        }

        if (_solveQueue.Count == 0)
        {
            _drainRunning = false;
            _hasLastEnqueued = false;
            Monitor.PulseAll(_queueLock);
            request = default;
            return false;
        }

        request = _solveQueue.Dequeue();
        if (_solveQueue.Count == 0)
            _hasLastEnqueued = false;
        return true;
    }

    private void ReleaseDrainLocked(ref List<TaskCompletionSource<bool>>? cancelledWaiters)
    {
        if (!_drainRunning) return;
        _drainRunning = false;
        if (_stopRequested)
        {
            DrainAndCollectQueueWaitersLocked(ref cancelledWaiters);
            _hasLastEnqueued = false;
        }
        else if (_solveQueue.Count == 0)
        {
            _hasLastEnqueued = false;
        }
        else
        {
            EnsureStageAWorkerStartedLocked();
        }
        Monitor.PulseAll(_queueLock);
    }

    private void DrainSolveQueueLoop(TaskCompletionSource<bool>? stopAfter)
    {
        bool handedOff = false;

        try
        {
            while (true)
            {
                SolveRequest request;
                List<TaskCompletionSource<bool>>? cancelledWaiters = null;
                bool hasNext;
                lock (_queueLock)
                {
                    hasNext = TryDequeueNextRequestLocked(out request, ref cancelledWaiters);
                    if (!hasNext)
                        handedOff = true;
                }

                if (!hasNext)
                {
                    CancelCollectedWaiters(cancelledWaiters);
                    return;
                }

                Exception? requestError = null;
                bool requestCancelled = false;
                try
                {
                    if (_stopRequested)
                        throw new OperationCanceledException();

                    if (TryFindUnfrozenL3Bounds(
                            request.ReqL3MinIx, request.ReqL3MaxIx, request.ReqL3MinIz, request.ReqL3MaxIz,
                            out long unMinIx, out long unMaxIx, out long unMinIz, out long unMaxIz))
                    {
                        SolveAndCommitRegionOnConsumer(unMinIx, unMaxIx, unMinIz, unMaxIz);
                    }

                    if (!AreAllL2SamplesFrozen(request.ReqL2MinX, request.ReqL2MaxX, request.ReqL2MinZ, request.ReqL2MaxZ))
                    {
                        throw new InvalidOperationException(
                            $"Stage A L2 range [{request.ReqL2MinX}..{request.ReqL2MaxX}] x [{request.ReqL2MinZ}..{request.ReqL2MaxZ}] " +
                            "remained incomplete after solving all required canonical L3 domains.");
                    }
                }
                catch (OperationCanceledException) when (_stopRequested)
                {
                    requestCancelled = true;
                }
                catch (Exception ex)
                {
                    requestError = ex;
                }

                bool completedStopTarget = false;
                TaskCompletionSource<bool>? done = request.Done;
                if (done != null)
                {
                    if (requestCancelled)
                        done.TrySetCanceled();
                    else if (requestError != null)
                        done.TrySetException(requestError);
                    else
                        done.TrySetResult(true);

                    if (stopAfter != null && ReferenceEquals(done, stopAfter))
                        completedStopTarget = true;
                }
                else if (requestError != null)
                {
                    Volatile.Write(ref _backgroundFault, ExceptionDispatchInfo.Capture(requestError));
                }

                if (completedStopTarget)
                {
                    List<TaskCompletionSource<bool>>? stopWaiters = null;
                    lock (_queueLock)
                    {
                        ReleaseDrainLocked(ref stopWaiters);
                        handedOff = true;
                    }
                    CancelCollectedWaiters(stopWaiters);
                    return;
                }
            }
        }
        finally
        {
            if (!handedOff)
            {
                List<TaskCompletionSource<bool>>? finallyWaiters = null;
                lock (_queueLock)
                    ReleaseDrainLocked(ref finallyWaiters);
                CancelCollectedWaiters(finallyWaiters);
            }
        }
    }

    private void SolveAndCommitRegionOnConsumer(long unMinIx, long unMaxIx, long unMinIz, long unMaxIz)
    {
        long minX = DomainIndex(unMinIx);
        long maxX = DomainIndex(unMaxIx);
        long minZ = DomainIndex(unMinIz);
        long maxZ = DomainIndex(unMaxIz);

        for (long z = minZ; z <= maxZ; z++)
            for (long x = minX; x <= maxX; x++)
                EnsureDomain(x, z);
    }

    // Domain partitioning intentionally uses a cross-shaped axial layout (design/geology-design.md,
    // design/watershed-streaming-design.md): domain index 0 spans the full L8 interpolation stencil
    // [CoreMinL3Ix..CoreMaxL3Ix], while every outer axis interval spans exactly one L7 sector (81 L3 nodes).
    // Axial strip domains (index 0 on one axis, outer on the other) therefore have asymmetric width vs height
    // while keeping every corner neighbor strictly covered by its 27-node frozen collar.
    private static long DomainIndex(long node)
    {
        if (node < CoreMinL3Ix) return WorldGrid.FloorDiv(node - CoreMinL3Ix, OuterSolveSpanNodes);
        if (node > CoreMaxL3Ix) return 1 + WorldGrid.FloorDiv(node - CoreMaxL3Ix - 1, OuterSolveSpanNodes);
        return 0;
    }

    private static (long Min, long Max) DomainBounds(long index)
    {
        if (index == 0) return (CoreMinL3Ix, CoreMaxL3Ix);
        long start = index < 0
            ? CoreMinL3Ix + index * OuterSolveSpanNodes
            : CoreMaxL3Ix + 1 + (index - 1) * OuterSolveSpanNodes;
        return (start, start + OuterSolveSpanNodes - 1);
    }

    // Four parity classes give every touching domain a distinct rank, including at corners.
    // An apron is narrower than one domain, so only the eight immediate neighbors can supply
    // frozen boundaries. Lower ranks always exist before this solve. Higher ranks depend on
    // this one. Even a distant query has a dependency chain at most three levels deep.
    private static long DomainRank(long x, long z) => (x & 1L) + 2L * (z & 1L);

    private void EnsureDomain(long x, long z)
    {
        if (_stopRequested) throw new OperationCanceledException();
        if (_solvedDomains.Contains((x, z))) return;
        long rank = DomainRank(x, z);
        for (long nz = z - 1; nz <= z + 1; nz++)
            for (long nx = x - 1; nx <= x + 1; nx++)
                if (DomainRank(nx, nz) < rank)
                    EnsureDomain(nx, nz);

        var bx = DomainBounds(x);
        var bz = DomainBounds(z);
        SolveAndCommitDomainOnConsumer(bx.Min, bx.Max, bz.Min, bz.Max);
        _solvedDomains.Add((x, z));
    }

    // --- Sparse Page Lookups & Lock-Free Catmull-Rom Sampling ---

    [MethodImpl(MethodImplOptions.AggressiveInlining)]
    private static void WorldToL2Cell(
        Meter xMeters, Meter zMeters,
        out long worldL2X, out long worldL2Z,
        out Fraction tx, out Fraction tz)
    {
        Fraction gxF = xMeters.Meters() * InvResampleSpacing;
        Fraction gzF = zMeters.Meters() * InvResampleSpacing;
        worldL2X = gxF.FloorToLong();
        worldL2Z = gzF.FloorToLong();
        tx = (gxF - Fraction.Of(worldL2X)).Limit01();
        tz = (gzF - Fraction.Of(worldL2Z)).Limit01();
    }

    [MethodImpl(MethodImplOptions.AggressiveInlining)]
    private static void ComputeRequiredGridBounds(
        Meter minXMeters, Meter maxXMeters, Meter minZMeters, Meter maxZMeters,
        out long reqL2MinX, out long reqL2MaxX, out long reqL2MinZ, out long reqL2MaxZ,
        out long reqL3MinIx, out long reqL3MaxIx, out long reqL3MinIz, out long reqL3MaxIz)
    {
        Meter loX = Meter.Min(minXMeters, maxXMeters);
        Meter hiX = Meter.Max(minXMeters, maxXMeters);
        Meter loZ = Meter.Min(minZMeters, maxZMeters);
        Meter hiZ = Meter.Max(minZMeters, maxZMeters);

        // 4x4 Catmull-Rom L2 stencil covering every point in [loX, hiX] x [loZ, hiZ]
        reqL2MinX = (loX.Meters() * InvResampleSpacing).FloorToLong() - 1L;
        reqL2MaxX = (hiX.Meters() * InvResampleSpacing).FloorToLong() + 2L;
        reqL2MinZ = (loZ.Meters() * InvResampleSpacing).FloorToLong() - 1L;
        reqL2MaxZ = (hiZ.Meters() * InvResampleSpacing).FloorToLong() + 2L;

        // Every L2 sample touches Voronoi quads [FloorDiv(g,3)-1 .. FloorDiv(g,3)+1] -> vertices [-1..+2]
        // plus their 1-ring for C1 gradients -> [-2..+3] L3 nodes.
        reqL3MinIx = WorldGrid.FloorDiv(reqL2MinX, L2PerL3Axis) - 2L;
        reqL3MaxIx = WorldGrid.FloorDiv(reqL2MaxX, L2PerL3Axis) + 3L;
        reqL3MinIz = WorldGrid.FloorDiv(reqL2MinZ, L2PerL3Axis) - 2L;
        reqL3MaxIz = WorldGrid.FloorDiv(reqL2MaxZ, L2PerL3Axis) + 3L;
    }

    [MethodImpl(MethodImplOptions.AggressiveInlining)]
    private L2Page? GetL2PageFast(long pageX, long pageZ)
    {
        (long instanceId, L2Page? cached) = t_lastL2Page;
        if (instanceId == _instanceId && cached != null && cached.Px == pageX && cached.Pz == pageZ)
            return cached;

        if (_l2Pages.TryGetValue((pageX, pageZ), out L2Page? page))
        {
            t_lastL2Page = (_instanceId, page);
            return page;
        }

        return null;
    }

    private bool AreAllL2SamplesFrozen(long minWorldL2X, long maxWorldL2X, long minWorldL2Z, long maxWorldL2Z)
    {
        long minPageX = WorldGrid.FloorDiv(minWorldL2X, L2PageSide);
        long maxPageX = WorldGrid.FloorDiv(maxWorldL2X, L2PageSide);
        long minPageZ = WorldGrid.FloorDiv(minWorldL2Z, L2PageSide);
        long maxPageZ = WorldGrid.FloorDiv(maxWorldL2Z, L2PageSide);

        for (long pageZ = minPageZ; pageZ <= maxPageZ; pageZ++)
        {
            long baseZ = pageZ * L2PageSide;
            int lz0 = minWorldL2Z > baseZ ? (int)(minWorldL2Z - baseZ) : 0;
            int lz1 = maxWorldL2Z < baseZ + L2PageSide - 1L ? (int)(maxWorldL2Z - baseZ) : L2PageSide - 1;

            for (long pageX = minPageX; pageX <= maxPageX; pageX++)
            {
                if (!_l2Pages.TryGetValue((pageX, pageZ), out L2Page? page))
                    return false;
                if (page.IsFull)
                    continue;

                long baseX = pageX * L2PageSide;
                int lx0 = minWorldL2X > baseX ? (int)(minWorldL2X - baseX) : 0;
                int lx1 = maxWorldL2X < baseX + L2PageSide - 1L ? (int)(maxWorldL2X - baseX) : L2PageSide - 1;

                for (int localL2Z = lz0; localL2Z <= lz1; localL2Z++)
                {
                    int row = localL2Z * L2PageSide;
                    for (int localL2X = lx0; localL2X <= lx1; localL2X++)
                    {
                        if (!Volatile.Read(ref page.HasSample[row + localL2X]))
                            return false;
                    }
                }
            }
        }

        return true;
    }

    private bool TryFindUnfrozenL3Bounds(
        long minWorldL3X, long maxWorldL3X, long minWorldL3Z, long maxWorldL3Z,
        out long unMinIx, out long unMaxIx, out long unMinIz, out long unMaxIz)
    {
        unMinIx = long.MaxValue;
        unMaxIx = long.MinValue;
        unMinIz = long.MaxValue;
        unMaxIz = long.MinValue;

        long minPageX = WorldGrid.FloorDiv(minWorldL3X, L3PageSide);
        long maxPageX = WorldGrid.FloorDiv(maxWorldL3X, L3PageSide);
        long minPageZ = WorldGrid.FloorDiv(minWorldL3Z, L3PageSide);
        long maxPageZ = WorldGrid.FloorDiv(maxWorldL3Z, L3PageSide);

        for (long pageZ = minPageZ; pageZ <= maxPageZ; pageZ++)
        {
            long baseZ = pageZ * L3PageSide;
            long clipMinZ = minWorldL3Z > baseZ ? minWorldL3Z : baseZ;
            long clipMaxZ = maxWorldL3Z < baseZ + L3PageSide - 1L ? maxWorldL3Z : baseZ + L3PageSide - 1L;

            for (long pageX = minPageX; pageX <= maxPageX; pageX++)
            {
                long baseX = pageX * L3PageSide;
                long clipMinX = minWorldL3X > baseX ? minWorldL3X : baseX;
                long clipMaxX = maxWorldL3X < baseX + L3PageSide - 1L ? maxWorldL3X : baseX + L3PageSide - 1L;

                if (!_l3Pages.TryGetValue((pageX, pageZ), out L3Page? page))
                {
                    if (clipMinX < unMinIx) unMinIx = clipMinX;
                    if (clipMaxX > unMaxIx) unMaxIx = clipMaxX;
                    if (clipMinZ < unMinIz) unMinIz = clipMinZ;
                    if (clipMaxZ > unMaxIz) unMaxIz = clipMaxZ;
                    continue;
                }

                if (page.IsFull)
                    continue;

                int lx0 = (int)(clipMinX - baseX);
                int lx1 = (int)(clipMaxX - baseX);
                int lz0 = (int)(clipMinZ - baseZ);
                int lz1 = (int)(clipMaxZ - baseZ);

                for (int lz = lz0; lz <= lz1; lz++)
                {
                    int row = lz * L3PageSide;
                    long wiz = baseZ + lz;
                    for (int lx = lx0; lx <= lx1; lx++)
                    {
                        if (!page.IsFrozen[row + lx])
                        {
                            long wix = baseX + lx;
                            if (wix < unMinIx) unMinIx = wix;
                            if (wix > unMaxIx) unMaxIx = wix;
                            if (wiz < unMinIz) unMinIz = wiz;
                            if (wiz > unMaxIz) unMaxIz = wiz;
                        }
                    }
                }
            }
        }

        return unMinIx <= unMaxIx && unMinIz <= unMaxIz;
    }

    private bool TrySampleFrozenL2DrainageArea(Meter xMeters, Meter zMeters, out AreaM2 drainageAreaM2)
    {
        WorldToL2Cell(xMeters, zMeters, out long worldL2X, out long worldL2Z, out Fraction tx, out Fraction tz);
        Fraction a00 = F0, a10 = F0, a01 = F0, a11 = F0;

        for (int rz = 0; rz < 2; rz++)
        {
            long gz = worldL2Z + rz;
            long pageZ = WorldGrid.FloorDiv(gz, L2PageSide);
            int rowOff = (int)(gz - pageZ * L2PageSide) * L2PageSide;
            long cachedPageX = long.MinValue;
            L2Page? page = null;

            for (int rx = 0; rx < 2; rx++)
            {
                long gx = worldL2X + rx;
                long pageX = WorldGrid.FloorDiv(gx, L2PageSide);
                if (pageX != cachedPageX)
                {
                    cachedPageX = pageX;
                    page = GetL2PageFast(pageX, pageZ);
                    if (page == null)
                    {
                        drainageAreaM2 = AreaM2.Zero;
                        return false;
                    }
                }

                int idx = rowOff + (int)(gx - pageX * L2PageSide);
                if (!page!.IsFull && !Volatile.Read(ref page.HasSample[idx]))
                {
                    drainageAreaM2 = AreaM2.Zero;
                    return false;
                }

                Fraction areaF = page.DrainageAreaM2[idx].SquareMeters();
                if (rz == 0)
                {
                    if (rx == 0) a00 = areaF; else a10 = areaF;
                }
                else
                {
                    if (rx == 0) a01 = areaF; else a11 = areaF;
                }
            }
        }

        Fraction blended = ModelMath.Lerp(ModelMath.Lerp(a00, a10, tx), ModelMath.Lerp(a01, a11, tx), tz);
        drainageAreaM2 = AreaM2.SquareMeters(Fraction.Max(F0, blended));
        return true;
    }

    private bool TrySampleRawL2(
        long worldL2X, long worldL2Z, Fraction tx, Fraction tz, bool needFull,
        out Meter elevAslMeters, out AreaM2 areaM2, out DischargeM3PerSec dischargeM3PerSec,
        out Meter tarnSupportMeters, out Meter tarnSurfaceAslMeters)
    {
        elevAslMeters = Meter.Zero;
        areaM2 = AreaM2.Zero;
        dischargeM3PerSec = DischargeM3PerSec.Zero;
        tarnSupportMeters = Meter.Zero;
        tarnSurfaceAslMeters = Meter.Zero;

        Fraction tx2 = tx * tx;
        Fraction tx3 = tx2 * tx;
        Fraction tz2 = tz * tz;
        Fraction tz3 = tz2 * tz;

        Fraction c0 = F0, c1 = F0, c2 = F0, c3 = F0;
        Fraction q00 = F0, q10 = F0, q01 = F0, q11 = F0;
        Fraction td00 = F0, td10 = F0, td01 = F0, td11 = F0;
        Fraction a00 = F0, a10 = F0, a01 = F0, a11 = F0;
        Fraction ts00 = F0, ts10 = F0, ts01 = F0, ts11 = F0;

        for (int rz = 0; rz < 4; rz++)
        {
            long gz = worldL2Z - 1L + rz;
            long pageZ = WorldGrid.FloorDiv(gz, L2PageSide);
            int localL2Z = (int)(gz - pageZ * L2PageSide);
            int rowOff = localL2Z * L2PageSide;

            long cachedPageX = long.MinValue;
            L2Page? page = null;
            Fraction p0 = F0, p1 = F0, p2 = F0, p3 = F0;

            for (int rx = 0; rx < 4; rx++)
            {
                long gx = worldL2X - 1L + rx;
                long pageX = WorldGrid.FloorDiv(gx, L2PageSide);
                if (pageX != cachedPageX)
                {
                    cachedPageX = pageX;
                    page = GetL2PageFast(pageX, pageZ);
                    if (page == null) return false;
                }

                int localL2X = (int)(gx - pageX * L2PageSide);
                int idx = rowOff + localL2X;
                if (!page!.IsFull && !Volatile.Read(ref page.HasSample[idx]))
                    return false;

                Fraction e = page.ElevationAslMeters[idx].Meters();
                if (rx == 0) p0 = e;
                else if (rx == 1) p1 = e;
                else if (rx == 2) p2 = e;
                else p3 = e;

                if (rz == 1)
                {
                    if (rx == 1)
                    {
                        q00 = page.DischargeM3PerSec[idx].CubicMetersPerSec();
                        td00 = page.TarnDepthMeters[idx].Meters();
                        if (needFull)
                        {
                            a00 = page.DrainageAreaM2[idx].SquareMeters();
                            ts00 = page.TarnSurfaceAslMeters[idx].Meters();
                        }
                    }
                    else if (rx == 2)
                    {
                        q10 = page.DischargeM3PerSec[idx].CubicMetersPerSec();
                        td10 = page.TarnDepthMeters[idx].Meters();
                        if (needFull)
                        {
                            a10 = page.DrainageAreaM2[idx].SquareMeters();
                            ts10 = page.TarnSurfaceAslMeters[idx].Meters();
                        }
                    }
                }
                else if (rz == 2)
                {
                    if (rx == 1)
                    {
                        q01 = page.DischargeM3PerSec[idx].CubicMetersPerSec();
                        td01 = page.TarnDepthMeters[idx].Meters();
                        if (needFull)
                        {
                            a01 = page.DrainageAreaM2[idx].SquareMeters();
                            ts01 = page.TarnSurfaceAslMeters[idx].Meters();
                        }
                    }
                    else if (rx == 2)
                    {
                        q11 = page.DischargeM3PerSec[idx].CubicMetersPerSec();
                        td11 = page.TarnDepthMeters[idx].Meters();
                        if (needFull)
                        {
                            a11 = page.DrainageAreaM2[idx].SquareMeters();
                            ts11 = page.TarnSurfaceAslMeters[idx].Meters();
                        }
                    }
                }
            }

            Fraction cr = CatmullRom1D(p0, p1, p2, p3, tx, tx2, tx3);
            if (rz == 0) c0 = cr;
            else if (rz == 1) c1 = cr;
            else if (rz == 2) c2 = cr;
            else c3 = cr;
        }

        Fraction elevF = CatmullRom1D(c0, c1, c2, c3, tz, tz2, tz3);
        elevAslMeters = Meter.Meters(elevF);

        // Discharge and tarn support use C1 cubic smoothstep so micro-facet damping has continuous derivatives
        // across 18 m L2 cell edges, whereas extensive drainage area and wet-corner water stage use exact
        // affine bilinear weights to avoid overshoot/ringing across steep valley walls.
        Fraction sx = tx * tx * (F3 - F2 * tx);
        Fraction sz = tz * tz * (F3 - F2 * tz);
        Fraction qF = ModelMath.Lerp(ModelMath.Lerp(q00, q10, sx), ModelMath.Lerp(q01, q11, sx), sz);
        Fraction tdF = ModelMath.Lerp(ModelMath.Lerp(td00, td10, sx), ModelMath.Lerp(td01, td11, sx), sz);
        dischargeM3PerSec = DischargeM3PerSec.M3PerSec(Fraction.Max(F0, qF));
        tarnSupportMeters = Meter.Meters(Fraction.Max(F0, tdF));

        if (needFull)
        {
            Fraction areaF = ModelMath.Lerp(ModelMath.Lerp(a00, a10, tx), ModelMath.Lerp(a01, a11, tx), tz);
            areaM2 = AreaM2.SquareMeters(Fraction.Max(F0, areaF));
            Fraction tarnSurfF = elevF;
            if (tarnSupportMeters > TarnSupportThresholdMeters)
            {
                Fraction w00 = (F1 - tx) * (F1 - tz);
                Fraction w10 = tx * (F1 - tz);
                Fraction w01 = (F1 - tx) * tz;
                Fraction w11 = tx * tz;
                Fraction sSurf = F0, sW = F0;
                Fraction minWetF = TarnSupportWeightMinMeters.Meters();
                if (td00 > minWetF) { sSurf += w00 * ts00; sW += w00; }
                if (td10 > minWetF) { sSurf += w10 * ts10; sW += w10; }
                if (td01 > minWetF) { sSurf += w01 * ts01; sW += w01; }
                if (td11 > minWetF) { sSurf += w11 * ts11; sW += w11; }
                if (sW > F1e_4) tarnSurfF = sSurf / sW;
            }
            tarnSurfaceAslMeters = Meter.Meters(tarnSurfF);
        }

        return true;
    }

    [MethodImpl(MethodImplOptions.AggressiveInlining)]
    private static Meter SampleBicubicCatmullRomPage(Meter[] grid, int localL2X, int localL2Z, Fraction tx, Fraction tz)
    {
        Fraction tx2 = tx * tx;
        Fraction tx3 = tx2 * tx;
        Fraction tz2 = tz * tz;
        Fraction tz3 = tz2 * tz;

        int r0 = (localL2Z - 1) * L2PageSide + (localL2X - 1);
        int r1 = r0 + L2PageSide;
        int r2 = r1 + L2PageSide;
        int r3 = r2 + L2PageSide;

        Fraction c0 = CatmullRom1D(grid[r0].Meters(), grid[r0 + 1].Meters(), grid[r0 + 2].Meters(), grid[r0 + 3].Meters(), tx, tx2, tx3);
        Fraction c1 = CatmullRom1D(grid[r1].Meters(), grid[r1 + 1].Meters(), grid[r1 + 2].Meters(), grid[r1 + 3].Meters(), tx, tx2, tx3);
        Fraction c2 = CatmullRom1D(grid[r2].Meters(), grid[r2 + 1].Meters(), grid[r2 + 2].Meters(), grid[r2 + 3].Meters(), tx, tx2, tx3);
        Fraction c3 = CatmullRom1D(grid[r3].Meters(), grid[r3 + 1].Meters(), grid[r3 + 2].Meters(), grid[r3 + 3].Meters(), tx, tx2, tx3);

        return Meter.Meters(CatmullRom1D(c0, c1, c2, c3, tz, tz2, tz3));
    }

    [MethodImpl(MethodImplOptions.AggressiveInlining)]
    private static Fraction CatmullRom1D(
        Fraction p0, Fraction p1, Fraction p2, Fraction p3,
        Fraction t, Fraction t2, Fraction t3)
    {
        return F0_5 * (
            F2 * p1
            + (-p0 + p2) * t
            + (F2 * p0 - F5 * p1 + F4 * p2 - p3) * t2
            + (-p0 + F3 * p1 - F3 * p2 + p3) * t3);
    }

    // --- Sparse Global Storage Pages & FIFO Request Entry ---

    private readonly struct SolveRequest
    {
        public readonly long ReqL2MinX;
        public readonly long ReqL2MaxX;
        public readonly long ReqL2MinZ;
        public readonly long ReqL2MaxZ;
        public readonly long ReqL3MinIx;
        public readonly long ReqL3MaxIx;
        public readonly long ReqL3MinIz;
        public readonly long ReqL3MaxIz;
        public readonly TaskCompletionSource<bool>? Done;

        public SolveRequest(
            long reqL2MinX, long reqL2MaxX, long reqL2MinZ, long reqL2MaxZ,
            long reqL3MinIx, long reqL3MaxIx, long reqL3MinIz, long reqL3MaxIz,
            TaskCompletionSource<bool>? done)
        {
            ReqL2MinX = reqL2MinX;
            ReqL2MaxX = reqL2MaxX;
            ReqL2MinZ = reqL2MinZ;
            ReqL2MaxZ = reqL2MaxZ;
            ReqL3MinIx = reqL3MinIx;
            ReqL3MaxIx = reqL3MaxIx;
            ReqL3MinIz = reqL3MinIz;
            ReqL3MaxIz = reqL3MaxIz;
            Done = done;
        }
    }

    private sealed class L3Page
    {
        public readonly bool[] IsFrozen = new bool[L3PageArea];
        public readonly Meter[] ElevationAslMeters = new Meter[L3PageArea];
        public readonly AreaM2[] DrainageAreaM2 = new AreaM2[L3PageArea];
        public readonly DischargeM3PerSec[] DischargeM3PerSec = new DischargeM3PerSec[L3PageArea];
        public readonly Meter[] TarnDepthMeters = new Meter[L3PageArea];
        public readonly Meter[] TarnSurfaceAslMeters = new Meter[L3PageArea];
        public int FrozenCount;
        public bool IsFull => FrozenCount == L3PageArea;
    }

    private sealed class L2Page
    {
        public readonly long Px;
        public readonly long Pz;
        public readonly bool[] HasSample = new bool[L2PageArea];
        public readonly Meter[] ElevationAslMeters = new Meter[L2PageArea];
        public readonly AreaM2[] DrainageAreaM2 = new AreaM2[L2PageArea];
        public readonly DischargeM3PerSec[] DischargeM3PerSec = new DischargeM3PerSec[L2PageArea];
        public readonly Meter[] TarnDepthMeters = new Meter[L2PageArea];
        public readonly Meter[] TarnSurfaceAslMeters = new Meter[L2PageArea];
        public int SampleCount;

        public bool IsFull => Volatile.Read(ref SampleCount) == L2PageArea;

        public L2Page(long px, long pz)
        {
            Px = px;
            Pz = pz;
        }
    }
}
