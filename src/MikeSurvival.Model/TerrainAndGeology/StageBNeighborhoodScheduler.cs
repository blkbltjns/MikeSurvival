using System;
using System.Collections.Generic;
using System.Diagnostics;
using System.Runtime.CompilerServices;
using System.Runtime.ExceptionServices;
using System.Threading;

namespace MikeSurvival.Model;

/// <summary>
/// Single-worker background scheduler for Stage B 3×3 L7 neighborhood preparation
/// and non-coalescing single-slot L7 background coverage requests.
/// </summary>
internal sealed class StageBNeighborhoodScheduler
{
    private const long ShutdownWaitSeconds = 5L;

    private sealed class NeighborhoodFocus
    {
        public readonly long X, Z, SectorX, SectorZ;
        public readonly int Generation;
        public readonly long Revision;

        public NeighborhoodFocus(long x, long z, int generation, NeighborhoodFocus? previous)
        {
            X = x;
            Z = z;
            Generation = generation;
            SectorX = WorldGrid.ParentCoord(x, WorldGrid.LevelsL7ToL3);
            SectorZ = WorldGrid.ParentCoord(z, WorldGrid.LevelsL7ToL3);
            Revision = previous == null
                ? 1
                : previous.Revision + (previous.SectorX == SectorX && previous.SectorZ == SectorZ ? 0 : 1);
        }

        public bool Covers(long sectorX, long sectorZ)
            => Math.Abs(SectorX - sectorX) <= 1 && Math.Abs(SectorZ - sectorZ) <= 1;
    }

    private sealed class BackgroundL7Request
    {
        public readonly Meter XMeters;
        public readonly Meter ZMeters;
        public readonly long L3X;
        public readonly long L3Z;
        public readonly int Generation;

        public BackgroundL7Request(Meter xMeters, Meter zMeters, long l3x, long l3z, int generation)
        {
            XMeters = xMeters;
            ZMeters = zMeters;
            L3X = l3x;
            L3Z = l3z;
            Generation = generation;
        }
    }

    private readonly StageBCoverageManager _owner;
    private readonly StageBPageCache _cache;
    private readonly Func<bool> _isDisposed;
    private readonly Action<UnifiedSubBasinDescriptor> _onResidentBasinEntered;

    private readonly object _queueLock = new();
    private readonly object _scheduleLock = new();
    private readonly StageBCoverageManager.SectorSchedule _schedule = new();
    private readonly Dictionary<UnifiedSubBasinId, long> _retryAt = new();
    private readonly Dictionary<UnifiedSubBasinId, int> _urgent = new();

    private Thread? _workerThread;
    private bool _workerStarted;
    private bool _workerBusy;
    private int _cancelGeneration;
    private int _activeWorkCancelGen;

    private volatile NeighborhoodFocus? _focus;
    private NeighborhoodFocus? _lastAdvertised;
    private bool _pendingNeighborhood;
    private BackgroundL7Request? _pendingL7Request;

    private ExceptionDispatchInfo? _neighborhoodFault;
    private int _blocked, _completedSectors, _preemptions, _deferrals, _outstanding, _undiscovered;

    internal int OutstandingNeighborhoodBasins => Volatile.Read(ref _outstanding);
    internal int UndiscoveredSectorCount => Volatile.Read(ref _undiscovered);
    internal int DeviceBlockedBasins => Volatile.Read(ref _blocked);
    internal int PreparedSectorCount => Volatile.Read(ref _completedSectors);
    internal int InterruptedBackgroundSolves => Volatile.Read(ref _preemptions);
    internal int DeferredBackgroundSolves => Volatile.Read(ref _deferrals);

    internal int PendingQueueCount
    {
        get
        {
            lock (_queueLock)
                return _pendingL7Request is not null ? 1 : 0;
        }
    }

    internal bool IsBackgroundWorkerRunning
    {
        get
        {
            lock (_queueLock)
                return _workerBusy;
        }
    }

    internal StageBNeighborhoodScheduler(
        StageBCoverageManager owner,
        StageBPageCache cache,
        Func<bool> isDisposed,
        Action<UnifiedSubBasinDescriptor> onResidentBasinEntered)
    {
        _owner = owner;
        _cache = cache;
        _isDisposed = isDisposed;
        _onResidentBasinEntered = onResidentBasinEntered;
    }

    internal void ThrowIfBackgroundFaulted()
        => Interlocked.Exchange(ref _neighborhoodFault, null)?.Throw();

    internal void BeginUrgent(UnifiedSubBasinId id)
    {
        lock (_queueLock)
        {
            _urgent.TryGetValue(id, out int count);
            _urgent[id] = count + 1;
            Monitor.PulseAll(_queueLock);
        }
    }

    internal void EndUrgent(UnifiedSubBasinId id)
    {
        lock (_queueLock)
        {
            if (_urgent.TryGetValue(id, out int count))
            {
                if (count <= 1) _urgent.Remove(id);
                else _urgent[id] = count - 1;
            }
            Monitor.PulseAll(_queueLock);
        }
    }

    internal bool InNeighborhood(UnifiedSubBasinDescriptor basin)
        => _focus?.Covers(
            WorldGrid.ParentCoord(basin.PourPointL3Ix, WorldGrid.LevelsL7ToL3),
            WorldGrid.ParentCoord(basin.PourPointL3Iz, WorldGrid.LevelsL7ToL3)) == true;

    internal bool IsSurveyPinned(UnifiedWatershedPartitionResult partition)
    {
        lock (_scheduleLock)
        {
            for (int i = 0; i < _schedule.Slots.Count; i++)
            {
                if (ReferenceEquals(_schedule.Slots[i].Survey, partition))
                    return true;
            }
            return false;
        }
    }

    internal void QueueNeighborhoodCoverage(Meter xMeters, Meter zMeters)
    {
        ThrowIfBackgroundFaulted();
        long x = WorldGrid.WorldToCoordLong(WorldGridLevel.L3, xMeters);
        long z = WorldGrid.WorldToCoordLong(WorldGridLevel.L3, zMeters);
        lock (_queueLock)
        {
            if (_isDisposed() || (_focus is { } old && old.X == x && old.Z == z)) return;
            _focus = new NeighborhoodFocus(x, z, _cancelGeneration, _focus);
            _pendingNeighborhood = true;
            EnsureWorkerStartedLocked();
            Monitor.PulseAll(_queueLock);
        }
    }

    internal void EnqueueL7CoverageAround(Meter xMeters, Meter zMeters)
    {
        if (_isDisposed()) return;
        long l3x = WorldGrid.WorldToCoordLong(WorldGridLevel.L3, xMeters);
        long l3z = WorldGrid.WorldToCoordLong(WorldGridLevel.L3, zMeters);
        lock (_queueLock)
        {
            if (_isDisposed()) return;
            if (_pendingL7Request is { } prev && prev.L3X == l3x && prev.L3Z == l3z)
                return;
            _pendingL7Request = new BackgroundL7Request(xMeters, zMeters, l3x, l3z, _cancelGeneration);
            EnsureWorkerStartedLocked();
            Monitor.PulseAll(_queueLock);
        }
    }

    internal void ClearPendingL7Slot()
    {
        lock (_queueLock)
            _pendingL7Request = null;
    }

    [MethodImpl(MethodImplOptions.AggressiveInlining)]
    internal bool IsGenerationCancelled(int cancelGeneration)
        => _isDisposed() || Volatile.Read(ref _cancelGeneration) != cancelGeneration;

    internal void DrainAndCancelBackgroundQueue()
    {
        int targetGen;
        lock (_queueLock)
        {
            targetGen = Interlocked.Increment(ref _cancelGeneration);
            _focus = null;
            _pendingNeighborhood = false;
            _pendingL7Request = null;
            Monitor.PulseAll(_queueLock);
        }

        long deadlineTicks = Stopwatch.GetTimestamp() + Stopwatch.Frequency * ShutdownWaitSeconds;
        lock (_queueLock)
        {
            while (_workerBusy && (_isDisposed() || _activeWorkCancelGen < targetGen))
            {
                long remainingTicks = deadlineTicks - Stopwatch.GetTimestamp();
                if (remainingTicks <= 0L)
                    break;
                int waitMs = (int)Math.Clamp((remainingTicks * 1000L) / Stopwatch.Frequency, 1L, 100L);
                Monitor.Wait(_queueLock, waitMs);
            }
        }
    }

    internal bool StopAndJoinOnDispose()
    {
        DrainAndCancelBackgroundQueue();
        Thread? worker;
        lock (_queueLock)
        {
            worker = _workerThread;
            Monitor.PulseAll(_queueLock);
        }
        return worker is null || !worker.IsAlive || Thread.CurrentThread == worker || worker.Join(5000);
    }

    private void EnsureWorkerStartedLocked()
    {
        if (_workerStarted || _isDisposed())
            return;
        _workerStarted = true;
        _workerThread = new Thread(BackgroundWorkerLoop)
        {
            IsBackground = true,
            Priority = ThreadPriority.BelowNormal,
            Name = "StageB-L7",
        };
        _workerThread.Start();
    }

    private void BackgroundWorkerLoop()
    {
        while (true)
        {
            BackgroundL7Request? l7Request = null;
            NeighborhoodFocus? focus = null;
            lock (_queueLock)
            {
                while (!_isDisposed() &&
                       (_workerBusy || (_pendingL7Request is null && (!_pendingNeighborhood || _urgent.Count != 0))))
                {
                    Monitor.Wait(_queueLock);
                }

                if (_isDisposed())
                {
                    Monitor.PulseAll(_queueLock);
                    return;
                }

                _workerBusy = true;
                _activeWorkCancelGen = _cancelGeneration;
                if (_pendingL7Request is not null)
                {
                    l7Request = _pendingL7Request;
                    _pendingL7Request = null;
                }
                else
                {
                    focus = _focus;
                    _pendingNeighborhood = false;
                }
            }

            if (l7Request is not null)
                RunBackgroundL7Slot(l7Request);
            else if (focus is not null)
                RunNeighborhoodTurn(focus);
            else
                ReleaseWorkerTurn(rearmNeighborhood: false, focus: null);
        }
    }

    private void ReleaseWorkerTurn(bool rearmNeighborhood, NeighborhoodFocus? focus)
    {
        lock (_queueLock)
        {
            _workerBusy = false;
            _activeWorkCancelGen = Volatile.Read(ref _cancelGeneration);
            if (rearmNeighborhood && focus is not null && ReferenceEquals(_focus, focus))
                _pendingNeighborhood = true;
            Monitor.PulseAll(_queueLock);
        }
    }

    private void RunBackgroundL7Slot(BackgroundL7Request request)
    {
        try
        {
            if (!IsGenerationCancelled(request.Generation))
                _owner.ExecuteBackgroundL7Step(request.XMeters, request.ZMeters, request.Generation);
        }
        catch (OperationCanceledException)
        {
            Interlocked.Increment(ref _preemptions);
        }
        catch (ObjectDisposedException) when (_isDisposed())
        {
        }
        catch (Exception error)
        {
            Volatile.Write(ref _neighborhoodFault, ExceptionDispatchInfo.Capture(error));
        }
        finally
        {
            ReleaseWorkerTurn(rearmNeighborhood: false, focus: null);
        }
    }

    private void RunNeighborhoodTurn(NeighborhoodFocus focus)
    {
        bool more = true;
        bool resetFocus = false;
        try
        {
            more = PrepareOne(focus);
        }
        catch (OperationCanceledException)
        {
            more = false;
            resetFocus = true;
            Interlocked.Increment(ref _preemptions);
        }
        catch (ObjectDisposedException) when (_isDisposed())
        {
            more = false;
        }
        catch (Exception error)
        {
            more = false;
            resetFocus = true;
            Volatile.Write(ref _neighborhoodFault, ExceptionDispatchInfo.Capture(error));
        }
        finally
        {
            lock (_queueLock)
            {
                if (resetFocus && ReferenceEquals(_focus, focus))
                {
                    _focus = null;
                    _pendingNeighborhood = false;
                }
                _workerBusy = false;
                _activeWorkCancelGen = Volatile.Read(ref _cancelGeneration);
                if (more && ReferenceEquals(_focus, focus))
                    _pendingNeighborhood = true;
                Monitor.PulseAll(_queueLock);
            }
        }
    }

    private void PublishNeighborhoodTelemetry(
        long focusX,
        long focusZ,
        long now,
        Dictionary<StageBCoverageManager.SectorSchedule.Slot, UnifiedSubBasinDescriptor>? candidates,
        out int complete,
        out int outstanding,
        out int unknown,
        out int blocked)
    {
        complete = 0;
        outstanding = 0;
        unknown = 0;
        blocked = 0;
        candidates?.Clear();

        foreach (var slot in _schedule.Slots)
        {
            if (slot.Survey == null) { ++unknown; continue; }
            bool missing = false;
            long best = long.MaxValue;
            foreach (var d in slot.Survey.SubBasins)
            {
                if (_cache.IsSubBasinSolved(d.Id)) continue;
                missing = true;
                ++outstanding;
                if (_retryAt.TryGetValue(d.Id, out var deadline) && now < deadline)
                {
                    if (deadline == long.MaxValue) ++blocked;
                    continue;
                }
                if (candidates != null)
                {
                    long dx = Math.Max(0, Math.Max(d.MinL3Ix - focusX, focusX - d.MaxL3Ix));
                    long dz = Math.Max(0, Math.Max(d.MinL3Iz - focusZ, focusZ - d.MaxL3Iz));
                    long distance = dx * dx + dz * dz;
                    if (distance < best || (distance == best && d.Id.CompareTo(candidates[slot].Id) < 0))
                    {
                        candidates[slot] = d;
                        best = distance;
                    }
                }
            }
            if (!missing) complete++;
        }

        Volatile.Write(ref _completedSectors, complete);
        Volatile.Write(ref _outstanding, outstanding);
        Volatile.Write(ref _blocked, blocked);
        Volatile.Write(ref _undiscovered, unknown);
    }

    private bool PrepareOne(NeighborhoodFocus focus)
    {
        if (IsGenerationCancelled(focus.Generation)) return false;
        if (_lastAdvertised == null
            || _lastAdvertised.Generation != focus.Generation
            || _lastAdvertised.Revision != focus.Revision)
        {
            lock (_scheduleLock)
                _schedule.Move(focus.SectorX, focus.SectorZ);
            _cache.ClearProtectedIds();
            foreach (var id in new List<UnifiedSubBasinId>(_retryAt.Keys))
            {
                if (_retryAt[id] <= Stopwatch.GetTimestamp()
                    || !_schedule.Slots.Exists(s => s.Survey?.TryGetSubBasin(id, out _) == true))
                {
                    _retryAt.Remove(id);
                }
            }
            foreach (var slot in _schedule.Slots)
            {
                if (slot.Survey != null)
                {
                    foreach (var d in slot.Survey.SubBasins)
                    {
                        if (_cache.IsSubBasinSolved(d.Id))
                            _onResidentBasinEntered(d);
                    }
                }
            }
            _lastAdvertised = focus;
            PublishNeighborhoodTelemetry(
                focus.X, focus.Z, Stopwatch.GetTimestamp(), candidates: null,
                out _, out _, out _, out _);
            _cache.TrimCacheIfNeeded();
        }

        UnifiedWatershedPartitionResult active = _cache.GetCanonicalSurvey(focus.X, focus.Z);
        if (!active.TryGetSubBasinAtL3(focus.X, focus.Z, out var primary) || primary == null)
            throw new InvalidOperationException("The active terrain cell has no owner.");
        if (!_cache.IsSubBasinSolved(primary.Id))
        {
            if (ReferenceEquals(focus, _focus))
            {
                var result = _cache.Publish(active, primary, out _, () =>
                    _isDisposed() || IsGenerationCancelled(focus.Generation)
                        ? StageBBackgroundMode.Cancel
                        : StageBBackgroundMode.PromoteToForeground);
                if (result == null) Interlocked.Increment(ref _preemptions);
            }
            _cache.TrimCacheIfNeeded();
            return true;
        }

        var candidates = new Dictionary<StageBCoverageManager.SectorSchedule.Slot, UnifiedSubBasinDescriptor>();
        PublishNeighborhoodTelemetry(
            focus.X, focus.Z, Stopwatch.GetTimestamp(), candidates,
            out int complete, out int outstanding, out int unknown, out int blocked);

        var selected = _schedule.Next(focus.X, focus.Z, s => s.Survey == null || candidates.ContainsKey(s));
        if (selected == null)
        {
            if (complete == 9 || (unknown == 0 && blocked == outstanding)) return false;
            lock (_queueLock)
            {
                if (_pendingL7Request is null && ReferenceEquals(focus, _focus))
                    Monitor.Wait(_queueLock, 250);
            }
            return true;
        }

        if (selected.Survey == null)
        {
            var surveyed = _cache.GetCanonicalSurvey(
                selected.X * WorldGrid.L3PerL7Axis, selected.Z * WorldGrid.L3PerL7Axis);
            lock (_scheduleLock)
                selected.Survey = surveyed;
            foreach (var d in surveyed.SubBasins)
            {
                if (_cache.IsSubBasinSolved(d.Id))
                    _onResidentBasinEntered(d);
            }
            _cache.TrimCacheIfNeeded();
            return true;
        }

        UnifiedSubBasinDescriptor candidate = candidates[selected];
        bool Matches(long x, long z) =>
            WorldGrid.ParentCoord(x, WorldGrid.LevelsL7ToL3) == selected.X &&
            WorldGrid.ParentCoord(z, WorldGrid.LevelsL7ToL3) == selected.Z &&
            selected.Survey.TryGetSubBasinAtL3(x, z, out var owner) && owner?.Id == candidate.Id;

        StageBBackgroundMode CheckBackgroundMode()
        {
            if (IsGenerationCancelled(focus.Generation)) return StageBBackgroundMode.Cancel;
            lock (_queueLock)
            {
                if (_urgent.ContainsKey(candidate.Id)) return StageBBackgroundMode.PromoteToForeground;
                if (_pendingL7Request is { } pendingL7)
                {
                    if (Matches(pendingL7.L3X, pendingL7.L3Z)) return StageBBackgroundMode.PromoteToForeground;
                    return StageBBackgroundMode.Cancel;
                }
                if (_urgent.Count != 0) return StageBBackgroundMode.Cancel;
            }
            NeighborhoodFocus? latest = _focus;
            if (latest == null || !latest.Covers(selected.X, selected.Z)) return StageBBackgroundMode.Cancel;
            if (!ReferenceEquals(latest, focus))
            {
                if (Matches(latest.X, latest.Z)) return StageBBackgroundMode.PromoteToForeground;
                if (!_cache.IsPublicPageResident(latest.X, latest.Z)) return StageBBackgroundMode.Cancel;
            }
            return StageBBackgroundMode.ContinueBackground;
        }

        if (CheckBackgroundMode() == StageBBackgroundMode.Cancel)
        {
            Interlocked.Increment(ref _preemptions);
            return true;
        }

        try
        {
            long start = Stopwatch.GetTimestamp();
            var published = _cache.PublishCore(selected.Survey, candidate, out bool changed, CheckBackgroundMode);
            if (published == null)
            {
                Interlocked.Increment(ref _preemptions);
                return true;
            }
            if (changed) selected.Charge(Stopwatch.GetTimestamp() - start);
            _retryAt.Remove(candidate.Id);
            _cache.TrimCacheIfNeeded();
        }
        catch (StageBDeferredException deferred)
        {
            Interlocked.Increment(ref _deferrals);
            _retryAt[candidate.Id] = deferred.DeviceLimit
                ? long.MaxValue
                : Stopwatch.GetTimestamp() + Stopwatch.Frequency * 5;
        }
        return true;
    }
}
