using System;
using System.Collections.Concurrent;
using System.Collections.Generic;
using System.Diagnostics;
using System.Runtime.CompilerServices;
using System.Threading;
using System.Threading.Tasks;

namespace MikeSurvival.Model;

/// <summary>
/// Owns canonical L7 watershed survey caching, resident Stage B sub-basin publications,
/// in-flight solve deduplication, public 54 m page indexing, hot decoded page LRU, and eviction.
/// </summary>
internal sealed class StageBPageCache
{
    private const int MaxPartitionCacheEntries = 64;

    // The caller holds a strong reference while it samples a page or
    // builds a routing grid. Eviction only detaches the public index.
    internal sealed class Publication
    {
        internal readonly StageBSubBasinOutput Surface;
        internal readonly ConcurrentDictionary<(long X, long Z), StageBL3Container> Pages = new();
        internal long LastUse = Stopwatch.GetTimestamp();
        private readonly StageBPageCache _owner;

        internal Publication(StageBSubBasinOutput surface, StageBPageCache owner)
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

        internal StageBL3Container Page((long X, long Z) key)
        {
            Touch();
            if (Pages.TryGetValue(key, out var page)) return page;
            page = Surface.ReadPage!(key.X, key.Z, Surface.Basin.Id);
            if (Pages.TryAdd(key, page)) _owner.RetainPage(this, key);
            return page;
        }
    }

    private readonly VoronoiRockiesTerrain _voronoi;
    private readonly RockiesGeologyField _geology;
    private readonly Meter _valleyDatumAslMeters;
    private readonly int _maxCachedSubBasins;
    private readonly int _maxCachedL3Containers;
    private readonly Func<bool> _isDisposed;
    private readonly Func<UnifiedSubBasinDescriptor, bool> _isInNeighborhood;
    private readonly Func<UnifiedWatershedPartitionResult, bool> _isSurveyPinnedBySchedule;
    private readonly Action<UnifiedSubBasinId> _beginUrgent;
    private readonly Action<UnifiedSubBasinId> _endUrgent;
    private readonly Action<UnifiedSubBasinDescriptor> _onSubBasinCommitted;

    private volatile IStageBSubBasinCompute? _gpuCompute;

    private readonly ConcurrentDictionary<(long L3x, long L3z), Publication> _pages = new();
    private readonly ConcurrentDictionary<UnifiedSubBasinId, Publication> _residentBasins = new();
    private readonly ConcurrentDictionary<UnifiedSubBasinId, Lazy<Publication?>> _inFlightSolves = new();
    private readonly object _solveLock = new();
    private readonly object _evictLock = new();
    private readonly Queue<(WeakReference<Publication> Owner, (long X, long Z) Key)> _hotPages = new();
    private volatile HashSet<UnifiedSubBasinId> _protectedIds = new();
    private long _mappedInteriorL3PageCount;

    private readonly ConcurrentDictionary<(long Sx, long Sz), Lazy<UnifiedWatershedPartitionResult>> _partitionCache = new();
    private readonly object _partitionCacheLock = new();
    private readonly Queue<(long Sx, long Sz)> _partitionCacheOrder = new();

    private long _inProgress;
    private long _initiated;
    private long _published;

    internal int CachedSubBasinCount => _residentBasins.Count;
    internal int CachedL3ContainerCount => _pages.Count;
    internal int MaxCachedSubBasins => _maxCachedSubBasins;
    internal int MaxCachedL3Containers => _maxCachedL3Containers;
    internal bool HasGpuCompute => _gpuCompute is not null;
    internal string ActiveBackendName => _gpuCompute?.BackendName ?? "Unattached";
    internal UnifiedSubBasinId CurrentTerrainJob => UnifiedSubBasinId.FromRaw(Volatile.Read(ref _inProgress));
    internal long TerrainSolvesStarted => Interlocked.Read(ref _initiated);
    internal long TerrainSolvesCompleted => Interlocked.Read(ref _published);

    internal StageBPageCache(
        VoronoiRockiesTerrain voronoi,
        RockiesGeologyField geology,
        Meter valleyDatumAslMeters,
        int maxCachedSubBasins,
        int maxCachedL3Containers,
        Func<bool> isDisposed,
        Func<UnifiedSubBasinDescriptor, bool> isInNeighborhood,
        Func<UnifiedWatershedPartitionResult, bool> isSurveyPinnedBySchedule,
        Action<UnifiedSubBasinId> beginUrgent,
        Action<UnifiedSubBasinId> endUrgent,
        Action<UnifiedSubBasinDescriptor> onSubBasinCommitted)
    {
        _voronoi = voronoi;
        _geology = geology;
        _valleyDatumAslMeters = valleyDatumAslMeters;
        _maxCachedSubBasins = maxCachedSubBasins;
        _maxCachedL3Containers = maxCachedL3Containers;
        _isDisposed = isDisposed;
        _isInNeighborhood = isInNeighborhood;
        _isSurveyPinnedBySchedule = isSurveyPinnedBySchedule;
        _beginUrgent = beginUrgent;
        _endUrgent = endUrgent;
        _onSubBasinCommitted = onSubBasinCommitted;
    }

    internal void AttachGpuCompute(IStageBSubBasinCompute? compute) => _gpuCompute = compute;

    internal bool IsSubBasinSolved(UnifiedSubBasinId id) => _residentBasins.ContainsKey(id);

    internal bool IsPublicPageResident(long l3x, long l3z)
        => _pages.TryGetValue((l3x, l3z), out var published)
            && _residentBasins.ContainsKey(published.Surface.Basin.Id);

    internal bool TryReadPage((long X, long Z) key, out StageBL3Container page)
    {
        if (_pages.TryGetValue(key, out var owner)
            && _residentBasins.TryGetValue(owner.Surface.Basin.Id, out var live)
            && ReferenceEquals(owner, live))
        {
            page = owner.Page(key);
            return true;
        }
        page = null!;
        return false;
    }

    [MethodImpl(MethodImplOptions.AggressiveInlining)]
    internal bool TrySampleCarved2mCell(long globalL0X, long globalL0Z, out Meter surfLocalM, out Meter regolithM)
    {
        long l3x = WorldGrid.ParentCoord(globalL0X, 3);
        long l3z = WorldGrid.ParentCoord(globalL0Z, 3);
        if (TryReadPage((l3x, l3z), out StageBL3Container container))
        {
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

    internal bool TryGetSolvedSubBasin(UnifiedSubBasinId id, out StageBSubBasinOutput? output)
    {
        if (_residentBasins.TryGetValue(id, out var owner))
        {
            output = Reconstruct(owner);
            return true;
        }
        output = null;
        return false;
    }

    internal StageBL3Container GetOrSolveL3Container(long l3x, long l3z, bool rejectMissingForPublishedReader)
    {
        if (TryReadPage((l3x, l3z), out StageBL3Container cached))
            return cached;
        if (rejectMissingForPublishedReader)
            throw new StageBCoverageManager.PageRequiredException(l3x, l3z);

        UnifiedWatershedPartitionResult partition = GetCanonicalSurvey(l3x, l3z);
        if (!partition.TryGetSubBasinAtL3(l3x, l3z, out UnifiedSubBasinDescriptor? target) || target is null)
            throw new InvalidOperationException($"Stage B watershed partition did not contain a sub-basin for L3 cell ({l3x}, {l3z}).");

        Publication publication = Publish(partition, target, out _)!;
        StageBL3Container page = publication.Page((l3x, l3z));
        TrimCacheIfNeeded(target.Id);
        return page;
    }

    internal StageBSubBasinOutput GetOrSolveBasinAtL3(long l3x, long l3z)
    {
        UnifiedWatershedPartitionResult partition = GetCanonicalSurvey(l3x, l3z);
        if (!partition.TryGetSubBasinAtL3(l3x, l3z, out UnifiedSubBasinDescriptor? target) || target is null)
            throw new InvalidOperationException($"Stage B watershed partition did not contain a sub-basin for L3 cell ({l3x}, {l3z}).");

        Publication owner = Publish(partition, target, out _)!;
        TrimCacheIfNeeded(target.Id);
        return Reconstruct(owner);
    }

    internal StageBSubBasinOutput GetWatershedSurface(UnifiedSubBasinDescriptor domain)
    {
        UnifiedWatershedPartitionResult survey = GetCanonicalSurvey(domain.PourPointL3Ix, domain.PourPointL3Iz);
        Publication publication = Publish(survey, domain, out _)!;
        TrimCacheIfNeeded(domain.Id);
        return publication.Surface;
    }

    internal UnifiedWatershedPartitionResult GetCanonicalSurvey(long l3x, long l3z)
    {
        long sx = WorldGrid.ParentCoord(l3x, WorldGrid.LevelsL7ToL3);
        long sz = WorldGrid.ParentCoord(l3z, WorldGrid.LevelsL7ToL3);
        return GetOrBuildCanonicalPartition(sx, sz);
    }

    private bool IsPartitionPinned(Lazy<UnifiedWatershedPartitionResult> entry)
    {
        if (!entry.IsValueCreated)
            return true;
        UnifiedWatershedPartitionResult partition = entry.Value;
        if (_isSurveyPinnedBySchedule(partition))
            return true;
        HashSet<UnifiedSubBasinId> protectedIds = _protectedIds;
        foreach (var basin in partition.SubBasins)
        {
            UnifiedSubBasinId id = basin.Id;
            if (_residentBasins.ContainsKey(id)
                || _inFlightSolves.ContainsKey(id)
                || protectedIds.Contains(id))
            {
                return true;
            }
        }
        return false;
    }

    private UnifiedWatershedPartitionResult GetOrBuildCanonicalPartition(long sx, long sz)
    {
        var key = (sx, sz);
        if (!_partitionCache.TryGetValue(key, out Lazy<UnifiedWatershedPartitionResult>? lazy))
        {
            var created = new Lazy<UnifiedWatershedPartitionResult>(
                () => UnifiedWatershedPartition.PartitionCanonicalL7Sectors(_voronoi, key.sx, key.sx, key.sz, key.sz),
                LazyThreadSafetyMode.ExecutionAndPublication);
            lock (_partitionCacheLock)
            {
                if (!_partitionCache.TryGetValue(key, out lazy))
                {
                    int remaining = _partitionCacheOrder.Count;
                    while (_partitionCacheOrder.Count >= MaxPartitionCacheEntries && remaining-- > 0)
                    {
                        var oldest = _partitionCacheOrder.Dequeue();
                        if (_partitionCache.TryGetValue(oldest, out var oldestLazy)
                            && IsPartitionPinned(oldestLazy))
                        {
                            _partitionCacheOrder.Enqueue(oldest);
                            continue;
                        }
                        _partitionCache.TryRemove(oldest, out _);
                    }
                    _partitionCache[key] = created;
                    _partitionCacheOrder.Enqueue(key);
                    lazy = created;
                }
            }
        }
        return lazy.Value;
    }

    internal static bool MatchesCanonicalDescriptor(UnifiedSubBasinDescriptor a, UnifiedSubBasinDescriptor b)
    {
        if (ReferenceEquals(a, b))
            return true;
        if (a.Id != b.Id
            || a.PublicationSector != b.PublicationSector
            || a.PourPointL3Ix != b.PourPointL3Ix
            || a.PourPointL3Iz != b.PourPointL3Iz
            || a.OriginXMeters != b.OriginXMeters
            || a.OriginZMeters != b.OriginZMeters
            || a.GridWidth != b.GridWidth
            || a.GridHeight != b.GridHeight
            || a.InBasinCellCount != b.InBasinCellCount
            || a.OutletFaces.Count != b.OutletFaces.Count)
        {
            return false;
        }

        for (int i = 0; i < a.OutletFaces.Count; i++)
        {
            if (a.OutletFaces[i] != b.OutletFaces[i])
                return false;
        }
        return true;
    }

    internal Publication? Publish(
        UnifiedWatershedPartitionResult partition,
        UnifiedSubBasinDescriptor desc,
        out bool changed,
        Func<StageBBackgroundMode>? backgroundMode = null)
    {
        if (_residentBasins.TryGetValue(desc.Id, out var present)
            && MatchesCanonicalDescriptor(present.Surface.Basin, desc))
        {
            changed = false;
            present.Touch();
            return present;
        }

        _beginUrgent(desc.Id);
        try
        {
            while (true)
            {
                Publication? result = PublishCore(partition, desc, out changed, backgroundMode);
                if (result != null) return result;
                if (backgroundMode != null) return null;
                if (_isDisposed()) throw new ObjectDisposedException(nameof(StageBCoverageManager));
            }
        }
        finally
        {
            _endUrgent(desc.Id);
        }
    }

    internal Publication? PublishCore(
        UnifiedWatershedPartitionResult partition,
        UnifiedSubBasinDescriptor desc,
        out bool changed,
        Func<StageBBackgroundMode>? backgroundMode)
    {
        if (_isDisposed())
            throw new ObjectDisposedException(nameof(StageBCoverageManager));
        if (!partition.TryGetSubBasin(desc.Id, out var canonical)
            || canonical is null
            || !MatchesCanonicalDescriptor(desc, canonical))
        {
            throw new ArgumentException("Only this world's complete canonical watershed can publish terrain.", nameof(desc));
        }

        if (_residentBasins.TryGetValue(desc.Id, out var hit))
        {
            if (!MatchesCanonicalDescriptor(hit.Surface.Basin, desc))
                throw new InvalidOperationException("The outlet has conflicting terrain surveys.");
            hit.Touch();
            changed = false;
            return hit;
        }

        if (backgroundMode != null && backgroundMode() == StageBBackgroundMode.Cancel)
        {
            changed = false;
            return null;
        }

        bool installed = false;
        var created = new Lazy<Publication?>(() =>
        {
            lock (_solveLock)
            {
                if (_residentBasins.TryGetValue(desc.Id, out var ready)) return ready;
                var backend = _gpuCompute ?? throw new InvalidOperationException(
                    "Geological evolution requires the attached GPU backend.");
                StageBSubBasinOutput? solved;
                Volatile.Write(ref _inProgress, desc.Id.Value);
                Interlocked.Increment(ref _initiated);
                try
                {
                    var input = new StageBSubBasinInput(desc, _voronoi, _geology, _valleyDatumAslMeters)
                    {
                        PublishPages = true,
                        MapPublishedFields = true,
                        BackgroundMode = backgroundMode
                    };
                    if (!backend.TrySolveSubBasin(input, out solved))
                        return null;
                }
                finally
                {
                    Volatile.Write(ref _inProgress, 0L);
                }

                if (solved == null || solved.ReadPage == null || !ReferenceEquals(solved.Basin, desc))
                    throw new InvalidOperationException("No matching compact geological surface was returned.");

                var owner = new Publication(solved, this);
                lock (_evictLock)
                {
                    if (_isDisposed())
                        throw new ObjectDisposedException(nameof(StageBCoverageManager));
                    foreach (var key in desc.InteriorL3Cells)
                    {
                        if (StageBCoverageManager.OwnsPublicPage(desc, key.Ix, key.Iz))
                            _pages[key] = owner;
                    }
                    _mappedInteriorL3PageCount += desc.InteriorL3Cells.Length;
                    _residentBasins[desc.Id] = owner;
                    Interlocked.Increment(ref _published);
                }
                installed = true;
                return owner;
            }
        }, LazyThreadSafetyMode.ExecutionAndPublication);

        Lazy<Publication?> pending = _inFlightSolves.GetOrAdd(desc.Id, created);
        Publication? publication;
        try
        {
            publication = pending.Value;
        }
        catch (StageBDeferredException) when (backgroundMode == null && !ReferenceEquals(pending, created))
        {
            // A joined speculative job was already releasing its workspace.
            // Retry at foreground priority. Never suppress a foreground failure.
            changed = false;
            return null;
        }
        finally
        {
            // Remove this exact entry after completion, including when a
            // foreground joiner observes an interruption before the producer.
            ((ICollection<KeyValuePair<UnifiedSubBasinId, Lazy<Publication?>>>)_inFlightSolves)
                .Remove(new KeyValuePair<UnifiedSubBasinId, Lazy<Publication?>>(desc.Id, pending));
        }

        if (publication == null)
        {
            if (backgroundMode == null && ReferenceEquals(pending, created))
                throw new InvalidOperationException($"Foreground Stage B solve for {desc.Id} returned no publication.");
            changed = false;
            return null;
        }

        changed = ReferenceEquals(created, pending) && installed;
        if (changed && !_isDisposed())
            _onSubBasinCommitted(desc);
        return publication;
    }

    // Dense rectangles are an explicit diagnostic request only. Reconstruct
    // even private upstream pages from the original backing, never a neighbor.
    private StageBSubBasinOutput Reconstruct(Publication owner)
    {
        owner.Touch();
        StageBSubBasinOutput solved = owner.Surface;
        UnifiedSubBasinDescriptor desc = solved.Basin;
        var pages = new StageBL3Container[desc.InteriorL3Cells.Length];
        Parallel.For(0, pages.Length, i =>
        {
            var (x, z) = desc.InteriorL3Cells[i];
            pages[i] = solved.ReadPage!(x, z, desc.Id);
        });
        return StageBL3Container.ReconstructSubBasinOutput(
            desc,
            _valleyDatumAslMeters,
            solved.PourPointBankfullOutflowM3PerSec,
            pages,
            rocks: solved.Rocks,
            outlets: solved.OutletResults,
            sedimentExportVolumesM3: solved.SedimentExportVolumesM3,
            sedimentExportSizesMeters: solved.SedimentExportSizesMeters,
            bedDiagnostics: solved.BedDiagnostics);
    }

    private void RetainPage(Publication owner, (long X, long Z) key)
    {
        if (_isDisposed()) return;
        // A reader can outlive either cache. This queue never pins an evicted mapping.
        lock (_evictLock)
        {
            if (_isDisposed()) return;
            _hotPages.Enqueue((new WeakReference<Publication>(owner), key));
            if (_hotPages.Count <= Math.Min(StageBCoverageManager.MaxDecodedL3Pages, _maxCachedL3Containers)) return;
            var victim = _hotPages.Dequeue();
            if (victim.Owner.TryGetTarget(out var surface))
                surface.Pages.TryRemove(victim.Key, out _);
        }
    }

    internal void ProtectSector(UnifiedWatershedPartitionResult partition)
    {
        var active = new HashSet<UnifiedSubBasinId>();
        foreach (var basin in partition.SubBasins) active.Add(basin.Id);
        lock (_evictLock) _protectedIds = active;
    }

    internal void ClearProtectedIds()
    {
        lock (_evictLock) _protectedIds = new HashSet<UnifiedSubBasinId>();
    }

    internal void TrimCacheIfNeeded(UnifiedSubBasinId? excludeBasinId = null)
    {
        bool OverBudget() => Volatile.Read(ref _mappedInteriorL3PageCount) > _maxCachedL3Containers
            || _residentBasins.Count > _maxCachedSubBasins;
        if (!OverBudget()) return;
        lock (_evictLock)
        {
            var candidates = new List<(long LastUse, Publication Owner)>();
            foreach (var entry in _residentBasins)
            {
                if (!_protectedIds.Contains(entry.Key)
                    && !_isInNeighborhood(entry.Value.Surface.Basin)
                    && (!excludeBasinId.HasValue || entry.Key != excludeBasinId.Value))
                {
                    candidates.Add((Volatile.Read(ref entry.Value.LastUse), entry.Value));
                }
            }
            candidates.Sort(static (a, b) => a.LastUse.CompareTo(b.LastUse));
            foreach (var (_, publication) in candidates)
            {
                if (!OverBudget()) break;
                UnifiedSubBasinDescriptor desc = publication.Surface.Basin;
                if (!_residentBasins.TryRemove(desc.Id, out _)) continue;
                _mappedInteriorL3PageCount -= desc.InteriorL3Cells.Length;
                foreach (var key in desc.InteriorL3Cells)
                {
                    if (StageBCoverageManager.OwnsPublicPage(desc, key.Ix, key.Iz))
                    {
                        ((ICollection<KeyValuePair<(long L3x, long L3z), Publication>>)_pages)
                            .Remove(new KeyValuePair<(long L3x, long L3z), Publication>(key, publication));
                    }
                }
            }
        }
    }

    internal void ClearOnDispose(bool workerJoined)
    {
        if (workerJoined)
        {
            lock (_evictLock)
            {
                _residentBasins.Clear();
                _pages.Clear();
                _mappedInteriorL3PageCount = 0;
                _hotPages.Clear();
            }
        }
        lock (_partitionCacheLock)
        {
            _partitionCache.Clear();
            _partitionCacheOrder.Clear();
        }
    }
}
