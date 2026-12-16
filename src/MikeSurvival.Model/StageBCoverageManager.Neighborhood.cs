using System;
using System.Collections.Generic;
using System.Diagnostics;
using System.Runtime.ExceptionServices;
using System.Threading;

namespace MikeSurvival.Model;

public sealed partial class StageBCoverageManager
{
    private sealed class NeighborhoodFocus
    {
        public readonly long X, Z, SectorX, SectorZ;
        public readonly int Generation;
        public readonly long Revision;
        public NeighborhoodFocus(long x,long z,int generation,NeighborhoodFocus? previous)
        {
            X=x; Z=z; Generation=generation;
            SectorX=WorldGrid.ParentCoord(x,WorldGrid.LevelsL7ToL3);
            SectorZ=WorldGrid.ParentCoord(z,WorldGrid.LevelsL7ToL3);
            Revision=previous==null ? 1 : previous.Revision +
                (previous.SectorX==SectorX && previous.SectorZ==SectorZ ? 0 : 1);
        }
        public bool Covers(long x,long z) => Math.Abs(SectorX-x)<=1 && Math.Abs(SectorZ-z)<=1;
    }

    // A virtual clock per world sector, maintained only by the terrain worker.
    internal sealed class SectorSchedule
    {
        internal sealed class Slot
        {
            public readonly long X,Z;
            public long Service;
            public bool Center;
            public UnifiedWatershedPartitionResult? Survey;
            internal Slot(long x,long z,long service) { X=x; Z=z; Service=service; }
            internal void Charge(long elapsed) => Service+=Math.Max(1L,Center ? elapsed : 8L*elapsed);
        }

        internal readonly List<Slot> Slots = new(9);
        internal void Move(long x,long z)
        {
            Slots.RemoveAll(s=>Math.Abs(s.X-x)>1 || Math.Abs(s.Z-z)>1);
            long minimum=Slots.Count==0 ? 0 : long.MaxValue;
            foreach (var s in Slots) minimum=Math.Min(minimum,s.Service);
            for (long j=z-1;j<=z+1;++j)
            for (long i=x-1;i<=x+1;++i)
            {
                var slot=Slots.Find(s=>s.X==i && s.Z==j);
                if (slot==null) Slots.Add(slot=new Slot(i,j,minimum));
                slot.Center=i==x && j==z;
            }
        }

        internal Slot? Next(long x,long z,Predicate<Slot> ready)
        {
            Slot? selected=null;
            long bestDistance=long.MaxValue;
            foreach (var s in Slots)
            {
                if (!ready(s)) continue;
                long dx=x-s.X*WorldGrid.L3PerL7Axis, dz=z-s.Z*WorldGrid.L3PerL7Axis;
                long distance=dx*dx+dz*dz;
                if (selected==null || s.Service<selected.Service ||
                    (s.Service==selected.Service && (distance<bestDistance ||
                    (distance==bestDistance && (s.Z<selected.Z || s.Z==selected.Z && s.X<selected.X)))))
                {
                    selected=s;
                    bestDistance=distance;
                }
            }
            return selected;
        }
    }

    private sealed class PreemptedException : OperationCanceledException { }
    private volatile NeighborhoodFocus? _focus;
    private NeighborhoodFocus? _lastAdvertised;
    private bool _pendingNeighborhood;
    private readonly SectorSchedule _schedule = new();
    private readonly Dictionary<UnifiedSubBasinId,long> _retryAt = new();
    private readonly Dictionary<UnifiedSubBasinId,int> _urgent = new();
    private readonly Queue<(WeakReference<Publication> Owner,(long X,long Z) Key)> _hotPages = new();
    private ExceptionDispatchInfo? _neighborhoodFault;
    private int _blocked, _completedSectors, _preemptions, _deferrals, _outstanding, _undiscovered;
    private long _inProgress, _initiated, _published;

    public UnifiedSubBasinId CurrentTerrainJob => UnifiedSubBasinId.FromRaw(Volatile.Read(ref _inProgress));
    public long TerrainSolvesStarted => Interlocked.Read(ref _initiated);
    public long TerrainSolvesCompleted => Interlocked.Read(ref _published);
    public int OutstandingNeighborhoodBasins => Volatile.Read(ref _outstanding);
    public int UndiscoveredSectorCount => Volatile.Read(ref _undiscovered);

    public int DeviceBlockedBasins => Volatile.Read(ref _blocked);
    public int PreparedSectorCount => Volatile.Read(ref _completedSectors);
    public int InterruptedBackgroundSolves => Volatile.Read(ref _preemptions);
    public int DeferredBackgroundSolves => Volatile.Read(ref _deferrals);
    public event Action<UnifiedSubBasinDescriptor>? NeighborhoodBasinReady;

    public void ThrowIfBackgroundFaulted() => Volatile.Read(ref _neighborhoodFault)?.Throw();

    /// <summary>Set the latest play focus. The worker continues without a stream of frame requests.</summary>
    public void QueueNeighborhoodCoverage(Meter xMeters,Meter zMeters)
    {
        ThrowIfBackgroundFaulted();
        long x=WorldGrid.WorldToCoordLong(WorldGridLevel.L3,xMeters);
        long z=WorldGrid.WorldToCoordLong(WorldGridLevel.L3,zMeters);
        lock (_queueLock)
        {
            if (_disposed!=0 || _focus is { } old && old.X==x && old.Z==z) return;
            _focus = new NeighborhoodFocus(x,z,_cancelGeneration,_focus);
            _pendingNeighborhood=true;
            EnsureStageBWorkerStartedLocked();
            Monitor.PulseAll(_queueLock);
        }
    }

    private bool InNeighborhood(UnifiedSubBasinDescriptor basin)
        => _focus?.Covers(WorldGrid.ParentCoord(basin.PourPointL3Ix,WorldGrid.LevelsL7ToL3),
                          WorldGrid.ParentCoord(basin.PourPointL3Iz,WorldGrid.LevelsL7ToL3))==true;

    private void RetainPage(Publication owner,(long X,long Z) key)
    {
        // A reader can outlive either cache. This queue never pins an evicted mapping.
        lock (_evictLock)
        {
            _hotPages.Enqueue((new WeakReference<Publication>(owner),key));
            if (_hotPages.Count<=Math.Min(4096,_maxCachedL3Containers)) return;
            var victim=_hotPages.Dequeue();
            if (victim.Owner.TryGetTarget(out var surface)) surface.Pages.TryRemove(victim.Key,out _);
        }
    }

    private void RunNeighborhoodTurn(NeighborhoodFocus focus)
    {
        bool more=true;
        try
        {
            more=PrepareOne(focus);
        }
        catch (PreemptedException) { Interlocked.Increment(ref _preemptions); }
        catch (Exception error)
        {
            more=false;
            Volatile.Write(ref _neighborhoodFault,ExceptionDispatchInfo.Capture(error));
        }
        finally
        {
            lock (_queueLock)
            {
                _drainRunning=false;
                if (more && ReferenceEquals(_focus,focus)) _pendingNeighborhood=true;
                Monitor.PulseAll(_queueLock);
            }
        }
    }

    private bool PrepareOne(NeighborhoodFocus focus)
    {
        if (IsGenerationCancelled(focus.Generation)) return false;
        if (_lastAdvertised==null || _lastAdvertised.Generation!=focus.Generation ||
            _lastAdvertised.Revision!=focus.Revision)
        {
            _schedule.Move(focus.SectorX,focus.SectorZ);
            lock (_evictLock) _protectedIds.Clear();
            foreach (var id in new List<UnifiedSubBasinId>(_retryAt.Keys))
                if (_retryAt[id]<=Stopwatch.GetTimestamp() ||
                    !_schedule.Slots.Exists(s=>s.Survey?.TryGetSubBasin(id,out _)==true)) _retryAt.Remove(id);
            foreach (var slot in _schedule.Slots)
                if (slot.Survey!=null)
                    foreach (var d in slot.Survey.SubBasins)
                        if (IsSubBasinSolved(d.Id)) NeighborhoodBasinReady?.Invoke(d);
            _lastAdvertised=focus;
            Volatile.Write(ref _completedSectors,0);
            TrimCacheIfNeeded();
        }
        var active=GetCanonicalSurvey(focus.X,focus.Z);
        if (!active.TryGetSubBasinAtL3(focus.X,focus.Z,out var primary) || primary==null)
            throw new InvalidOperationException("The active terrain cell has no owner.");
        if (!IsSubBasinSolved(primary.Id))
        {
            if (ReferenceEquals(focus,_focus)) EnsureBasinSolved(active,primary);
            TrimCacheIfNeeded();
            return true;
        }
        long now=Stopwatch.GetTimestamp();
        int complete=0, outstanding=0, unknown=0, blocked=0;
        var candidates=new Dictionary<SectorSchedule.Slot,UnifiedSubBasinDescriptor>();
        foreach (var slot in _schedule.Slots)
        {
            if (slot.Survey==null) { ++unknown; continue; }
            bool missing=false;
            long best=long.MaxValue;
            foreach (var d in slot.Survey.SubBasins)
            {
                if (IsSubBasinSolved(d.Id)) continue;
                missing=true;
                ++outstanding;
                if (_retryAt.TryGetValue(d.Id,out var deadline) && now<deadline)
                {
                    if (deadline==long.MaxValue) ++blocked;
                    continue;
                }
                long dx=Math.Max(0,Math.Max(d.MinL3Ix-focus.X,focus.X-d.MaxL3Ix));
                long dz=Math.Max(0,Math.Max(d.MinL3Iz-focus.Z,focus.Z-d.MaxL3Iz));
                long distance=dx*dx+dz*dz;
                if (distance<best || distance==best && d.Id.CompareTo(candidates[slot].Id)<0)
                {
                    candidates[slot]=d;
                    best=distance;
                }
            }
            if (!missing) complete++;
        }
        Volatile.Write(ref _completedSectors,complete);
        Volatile.Write(ref _outstanding,outstanding);
        Volatile.Write(ref _blocked,blocked);
        Volatile.Write(ref _undiscovered,unknown);
        var selected=_schedule.Next(focus.X,focus.Z,s=>s.Survey==null || candidates.ContainsKey(s));
        if (selected==null)
        {
            if (complete==9 || (unknown==0 && blocked==outstanding)) return false;
            lock (_queueLock)
                if (_solveQueue.Count==0 && ReferenceEquals(focus,_focus)) Monitor.Wait(_queueLock,250);
            return true;
        }
        if (selected.Survey==null)
        {
            selected.Survey=GetCanonicalSurvey(selected.X*WorldGrid.L3PerL7Axis,selected.Z*WorldGrid.L3PerL7Axis);
            foreach (var d in selected.Survey.SubBasins)
                if (IsSubBasinSolved(d.Id)) NeighborhoodBasinReady?.Invoke(d);
            TrimCacheIfNeeded();
            return true;
        }

        var candidate=candidates[selected];
        bool Matches(long x,long z) =>
            WorldGrid.ParentCoord(x,WorldGrid.LevelsL7ToL3)==selected.X &&
            WorldGrid.ParentCoord(z,WorldGrid.LevelsL7ToL3)==selected.Z &&
            selected.Survey.TryGetSubBasinAtL3(x,z,out var owner) && owner?.Id==candidate.Id;
        bool BackgroundPending()
        {
            if (IsGenerationCancelled(focus.Generation)) throw new PreemptedException();
            lock (_queueLock)
            {
                if (_urgent.ContainsKey(candidate.Id)) return false;
                if (_solveQueue.Count!=0)
                {
                    var request=_solveQueue.Peek();
                    if (Matches(request.L3X,request.L3Z)) return false;
                    throw new PreemptedException();
                }
                if (_urgent.Count!=0) throw new PreemptedException();
            }
            var latest=_focus;
            if (latest==null || !latest.Covers(selected.X,selected.Z)) throw new PreemptedException();
            if (!ReferenceEquals(latest,focus))
            {
                if (Matches(latest.X,latest.Z)) return false;
                if (!_pages.TryGetValue((latest.X,latest.Z),out var published) ||
                    !IsSubBasinSolved(published.Surface.Basin.Id)) throw new PreemptedException();
            }
            return true;
        }
        BackgroundPending();
        try
        {
            long start=Stopwatch.GetTimestamp();
            PublishCore(selected.Survey,candidate,out bool changed,BackgroundPending);
            if (changed) selected.Charge(Stopwatch.GetTimestamp()-start);
            _retryAt.Remove(candidate.Id);
            TrimCacheIfNeeded();
        }
        catch (StageBDeferredException deferred)
        {
            Interlocked.Increment(ref _deferrals);
            _retryAt[candidate.Id]=deferred.DeviceLimit ? long.MaxValue : Stopwatch.GetTimestamp()+Stopwatch.Frequency*5;
        }
        return true;
    }
}
