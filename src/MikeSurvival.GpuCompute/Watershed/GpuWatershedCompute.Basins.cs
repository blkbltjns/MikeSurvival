using System;
using System.Collections.Generic;
using System.Runtime.CompilerServices;
using System.Runtime.InteropServices;
using System.Threading;
using System.Threading.Tasks;
using MikeSurvival.Model;

namespace MikeSurvival.GpuCompute;

public sealed partial class GpuWatershedCompute
{
    public bool HasResidentSubBasin(UnifiedSubBasinId id) => _residentIdSet.ContainsKey(id);

    /// <summary>
    /// Loads a watershed into GPU memory and sets it as the active primary watershed.
    /// When <paramref name="clearOthers"/> is true (default), frees all previously resident watersheds first.
    /// </summary>
    public void LoadSubBasin(
        UnifiedBasinStaticGrid staticGrid,
        UnifiedCell2mDynamic[]? initialState = null,
        bool clearOthers = true)
    {
        if (staticGrid == null) throw new ArgumentNullException(nameof(staticGrid));
        RunOnGpuThread(() => LoadSubBasinOnWorker(staticGrid, initialState, makePrimary: true, clearOthers: clearOthers));
    }

    /// <summary>
    /// Loads an additional neighboring watershed into GPU memory without unloading existing resident watersheds.
    /// </summary>
    public void LoadAdditionalSubBasin(
        UnifiedBasinStaticGrid staticGrid,
        UnifiedCell2mDynamic[]? initialState = null)
    {
        if (staticGrid == null) throw new ArgumentNullException(nameof(staticGrid));
        RunOnGpuThread(() => LoadSubBasinOnWorker(staticGrid, initialState, makePrimary: false, clearOthers: false));
    }

    /// <summary>Load a new watershed and finish its weather history before publishing residency.</summary>
    public void LoadAndSpinUpWatershed(
        Func<UnifiedBasinStaticGrid> assemble,
        RockiesWeatherModel weather,
        int startDayOfYear,
        int targetDayOfYear,
        double targetHourOfDay,
        double targetWorldTimeSec,
        bool runStage2 = true)
    {
        ArgumentNullException.ThrowIfNull(assemble);
        ArgumentNullException.ThrowIfNull(weather);
        var input = PrepareFreshWatershed(assemble);
        if (input.Statics.Length >= 4_000_000)
            GC.Collect(GC.MaxGeneration, GCCollectionMode.Aggressive, blocking: true, compacting: true);
        var start = new SeasonalStart(weather, startDayOfYear, targetDayOfYear, targetHourOfDay, targetWorldTimeSec, runStage2);
        RunOnGpuThread(() =>
        {
            if (_residentBasins.ContainsKey(input.Descriptor.Id) || _pages.ContainsKey(input.Descriptor.Id))
                throw new InvalidOperationException("Seasonal initialization requires a new watershed.");
            LoadPreparedOnWorker(input, makePrimary: false, clearOthers: false, start);
        });
    }

    /// <summary>
    /// Switches the active primary watershed in O(1) if it is already resident in GPU memory.
    /// </summary>
    public bool TrySetPrimaryResidentSubBasin(UnifiedSubBasinId id)
    {
        return RunOnGpuThread(() =>
        {
            if (_pages.ContainsKey(id))
                RestoreOnWorker(id);
            if (!_residentBasins.TryGetValue(id, out ResidentSubBasin? found))
                return false;
            if (_activeOnly && !ReferenceEquals(_primaryBasin, found))
                WithdrawAllPublicationsOnWorker();
            bool samePrimary = ReferenceEquals(_primaryBasin, found);
            PublishPrimary(found, samePrimary ? _publishedPrimary?.ClimateSummary : null);
            Volatile.Write(ref _primaryTotalTileCount, found.TileCount);
            return true;
        });
    }

    /// <summary>
    /// Evicts resident non-primary watersheds outside <paramref name="keepIds"/> and enforces
    /// <paramref name="maxResidentStorageBytes"/> by paging out the farthest non-primary watersheds first.
    /// </summary>
    public void TrimResidentBasins(
        HashSet<UnifiedSubBasinId> keepIds,
        double playerXMeters,
        double playerZMeters,
        long maxResidentStorageBytes = DefaultMaxResidentStorageBytes)
    {
        RunOnGpuThread(() => TrimResidentBasinsOnWorker(keepIds, playerXMeters, playerZMeters, maxResidentStorageBytes));
    }

    private void IncludeRetainedDependencies(HashSet<UnifiedSubBasinId> keepIds)
        => keepIds.UnionWith(_editedBasins);

    public bool HasRoutingState(UnifiedSubBasinId id) =>
        RunOnGpuThread(() => _residentBasins.ContainsKey(id) || _pages.ContainsKey(id));

    /// <summary>Completed minutes since the initial epoch, or -1 for an unloaded watershed.</summary>
    public long GetCanonicalMinute(UnifiedSubBasinId id) => RunOnGpuThread(() =>
        _residentBasins.TryGetValue(id, out var basin) ? basin.LastCanonicalMinute :
        _pages.TryGetValue(id, out var page) ? page.State.Basin.LastCanonicalMinute : -1L);

    /// <summary>
    /// Withdraw an outgoing live view and release device storage before restoring or
    /// initializing the next outlet. Retain the exact clock and state of each old outlet.
    /// </summary>
    public void PreparePrimarySwitch(UnifiedSubBasinId target) => RunOnGpuThread(() =>
    {
        if (!_activeOnly || _primaryBasin?.Descriptor.Id != target)
        {
            _activeOnly = true;
            WithdrawAllPublicationsOnWorker();
        }
        foreach (var id in new List<UnifiedSubBasinId>(_residentBasins.Keys))
        {
            if (id != target)
                PageOutOnWorker(id);
        }
    });

    private void WithdrawAllPublicationsOnWorker()
    {
        _publishedMinute = -1;
        _snapshots = Array.Empty<BasinSnapshot>();
        _liveView = null;
        _latestClipmapSnapshot = null;
        ClearPublishedClimateSummary();
        Interlocked.Increment(ref _publicationRevision);
    }

    private void WithdrawPublishedBasinOnWorker(UnifiedSubBasinId id)
    {
        bool changed = false;
        BasinSnapshot[] current = _snapshots;
        if (current.Length != 0)
        {
            BasinSnapshot[] retained = Array.FindAll(current, s => s.Basin.Descriptor.Id != id);
            if (retained.Length != current.Length)
            {
                _snapshots = retained;
                changed = true;
            }
        }
        if (_liveView is { } live && Array.Exists(live.Snapshots, s => s.Basin.Descriptor.Id == id))
        {
            _liveView = null;
            changed = true;
        }
        if (_publishedPrimary?.Descriptor?.Id == id)
        {
            ClearPublishedClimateSummary();
            changed = true;
        }
        if (changed)
            Interlocked.Increment(ref _publicationRevision);
    }

    // Shared atomic single-basin eviction: prevents any basin from existing simultaneously
    // in _residentBasins and _pages, and strips stale snapshot references cleanly.
    private void EvictSingleBasinOnWorker(UnifiedSubBasinId id)
    {
        _editedBasins.Remove(id);
        _pages.Remove(id);
        RemoveResidentBasinOnWorker(id);
        WithdrawPublishedBasinOnWorker(id);
    }

    // A superseded replay can stop between any two minutes. Its intermediate
    // state belongs to the solver until an actual publication makes it current.
    private bool MayEdit(ResidentSubBasin basin) => !_activeOnly
        || (ReferenceEquals(basin, _primaryBasin)
            && _snapshots.Length == 1
            && ReferenceEquals(_snapshots[0].Basin, basin)
            && _publishedMinute == basin.LastCanonicalMinute);

    private void PageOutOnWorker(UnifiedSubBasinId id, HashSet<UnifiedSubBasinId>? protectedIds = null)
    {
        var basin = _residentBasins[id];
        var state = basin.Published ?? ReadBasinSnapshot(basin);
        basin.LastUsedSeq = ++_pageSeq;
        _pages[id] = (
            state,
            _vk!.BufferGetData(basin.BufTileFlags!),
            _vk.BufferGetData(basin.BufLoss!, 0UL, (ulong)LossBytes(basin.CellCount)));
        _residentBasins.Remove(id);
        _residentIdSet.TryRemove(id, out _);
        FreeSingleBasinOnWorker(basin);
        if (ReferenceEquals(_primaryBasin, basin))
        {
            PublishPrimary(null);
            Volatile.Write(ref _primaryTotalTileCount, 0);
        }
        RecalcVramStatsOnWorker();
        TrimCpuPagesOnWorker(protectedIds, excludeId: id);
        PruneEvictedSnapshotsOnWorker();
    }

    private static unsafe ulong PagedBasinBytes((BasinSnapshot State, byte[] Tiles, byte[] Loss) page)
    {
        var b = page.State.Basin;
        ulong bytes = (ulong)(page.Tiles?.LongLength ?? 0L)
            + (ulong)(page.Loss?.LongLength ?? 0L)
            + (ulong)(b.CpuStatics?.LongLength ?? 0L) * (ulong)sizeof(GpuStaticCell)
            + (ulong)(b.Profiles?.LongLength ?? 0L) * sizeof(uint);
        if (page.State.Image is { } img)
        {
            bytes += (ulong)img.MappedBytes;
        }
        else
        {
            bytes += (ulong)(page.State.Data?.LongLength ?? 0L) * (ulong)sizeof(GpuDynCell)
                + (ulong)(page.State.BedDelta?.LongLength ?? 0L);
            if (page.State.Wet is { } wet)
            {
                bytes += (ulong)(wet.Dir?.LongLength ?? 0L) * sizeof(uint);
                if (wet.Blocks != null)
                {
                    foreach (var block in wet.Blocks)
                        bytes += (ulong)(block?.LongLength ?? 0L);
                }
            }
        }
        return bytes;
    }

    private void PruneEvictedSnapshotsOnWorker()
    {
        bool pruned = false;
        if (_snapshots.Length != 0)
        {
            var retained = _activeOnly
                ? Array.FindAll(_snapshots, s => ReferenceEquals(s.Basin, _primaryBasin))
                : Array.FindAll(_snapshots, s =>
                {
                    var sid = s.Basin.Descriptor.Id;
                    if (_residentBasins.TryGetValue(sid, out var resident))
                        return ReferenceEquals(s.Basin, resident);
                    return _pages.TryGetValue(sid, out var page) && ReferenceEquals(s.Basin, page.State.Basin);
                });
            if (retained.Length != _snapshots.Length)
            {
                _snapshots = retained;
                pruned = true;
            }
        }
        DisplayView? live = _liveView;
        bool liveStale = live != null && Array.Exists(live.Snapshots, s =>
        {
            var sid = s.Basin.Descriptor.Id;
            if (_activeOnly)
                return !ReferenceEquals(s.Basin, _primaryBasin) || !_residentBasins.ContainsKey(sid);
            if (s.Window != null)
                return !_residentBasins.TryGetValue(sid, out var res) || !ReferenceEquals(s.Basin, res);
            if (_residentBasins.TryGetValue(sid, out var resident))
                return !ReferenceEquals(s.Basin, resident);
            return !_pages.TryGetValue(sid, out var page) || !ReferenceEquals(s.Basin, page.State.Basin);
        });
        if (pruned || liveStale)
        {
            _liveView = null;
            Interlocked.Increment(ref _publicationRevision);
        }
    }

    private void TrimCpuPagesOnWorker(HashSet<UnifiedSubBasinId>? protectedIds, UnifiedSubBasinId? excludeId = null)
    {
        if (_pages.Count == 0)
            return;

        ulong totalBytes = 0UL;
        var entryBytes = new Dictionary<UnifiedSubBasinId, ulong>(_pages.Count);
        foreach (var kv in _pages)
        {
            ulong bytes = PagedBasinBytes(kv.Value);
            entryBytes[kv.Key] = bytes;
            totalBytes += bytes;
        }

        if (totalBytes <= MaxPagedCpuBytes)
            return;

        bool removed = false;
        while (totalBytes > MaxPagedCpuBytes)
        {
            UnifiedSubBasinId oldestId = default;
            long oldestSeq = long.MaxValue;
            bool found = false;

            foreach (var kv in _pages)
            {
                var id = kv.Key;
                var page = kv.Value;
                if (_editedBasins.Contains(id)
                    || page.State.Basin.AwaitingInput
                    || (page.State.Edits is { Count: > 0 })
                    || (excludeId.HasValue && id == excludeId.Value)
                    || (protectedIds != null && protectedIds.Contains(id)))
                    continue;

                if (!found || page.State.Basin.LastUsedSeq < oldestSeq)
                {
                    oldestSeq = page.State.Basin.LastUsedSeq;
                    oldestId = id;
                    found = true;
                }
            }

            if (!found)
                break;

            _pages.Remove(oldestId);
            totalBytes -= entryBytes[oldestId];
            removed = true;
        }

        if (removed)
            PruneEvictedSnapshotsOnWorker();
    }

    private ResidentSubBasin RestoreOnWorker(UnifiedSubBasinId id)
    {
        if (_residentBasins.TryGetValue(id, out var current))
            return current;
        var page = _pages[id];
        var old = page.State.Basin;
        var b = CreateResidentBasinBuffersOnWorker(
            old.Descriptor,
            old.CpuStatics,
            page.State.Image == null ? page.State.Data : null,
            page.Tiles,
            old.Profiles,
            page.State.Image == null ? page.State.BedDelta : null,
            page.State.Wet,
            old.Directory,
            image: page.State.Image);
        // Restored basins share CPU statics with retained pre-eviction readers.
        b.DisplayTerrain = old.DisplayTerrain;
        try
        {
            _vk!.BufferUpdate(b.BufLoss!, 0UL, page.Loss);
            RestoreDepthEdits(b, page.State);
        }
        catch
        {
            FreeSingleBasinOnWorker(b);
            throw;
        }
        b.LastCanonicalMinute = old.LastCanonicalMinute;
        b.History = old.History;
        b.InputCursor = old.InputCursor;
        b.AwaitingInput = old.AwaitingInput;
        _pages.Remove(id);
        _residentBasins[id] = b;
        _residentIdSet[id] = 1;

        // Rebind any published snapshot referencing the retired paged ResidentSubBasin instance.
        bool rewrote = false;
        BasinSnapshot[] snaps = _snapshots;
        if (snaps.Length != 0)
        {
            for (int i = 0; i < snaps.Length; i++)
            {
                if (ReferenceEquals(snaps[i].Basin, old))
                {
                    if (!rewrote)
                    {
                        snaps = (BasinSnapshot[])snaps.Clone();
                        rewrote = true;
                    }
                    BasinSnapshot prev = snaps[i];
                    BasinSnapshot updated = prev with { Basin = b };
                    snaps[i] = updated;
                    if (ReferenceEquals(prev, page.State))
                        b.Published = updated;
                }
            }
            if (rewrote)
            {
                _snapshots = snaps;
                _liveView = null;
                Interlocked.Increment(ref _publicationRevision);
            }
        }
        else
        {
            PruneEvictedSnapshotsOnWorker();
        }

        RecalcVramStatsOnWorker();
        return b;
    }

    public void DiscardRoutingStates()
    {
        lock (_queueLock)
        {
            _hasPendingLiveRequest = false;
            _pendingLiveRequest = default;
            _pendingLiveHandler = null;
        }
        RunOnGpuThread(() =>
        {
            FreeAllBasinsOnWorker();
            WithdrawAllPublicationsOnWorker();
        });
    }

    private long TotalResidentStorageBytes()
    {
        long total = _sharedStagingVramBytes;
        foreach (ResidentSubBasin b in _residentBasins.Values)
            total += b.TotalStorageBytes;
        return total;
    }

    private void TrimResidentBasinsOnWorker(
        HashSet<UnifiedSubBasinId> keepIds,
        double playerXMeters,
        double playerZMeters,
        long maxResidentStorageBytes)
    {
        var toRemove = new List<UnifiedSubBasinId>();
        if (keepIds != null)
        {
            keepIds = new HashSet<UnifiedSubBasinId>(keepIds);
            IncludeRetainedDependencies(keepIds);
            bool removedPages = false;
            foreach (var id in new List<UnifiedSubBasinId>(_pages.Keys))
            {
                if (!keepIds.Contains(id))
                    removedPages |= _pages.Remove(id);
            }
            if (removedPages)
                PruneEvictedSnapshotsOnWorker();
        }
        foreach (var kv in _residentBasins)
        {
            if (_primaryBasin != null && kv.Key == _primaryBasin.Descriptor.Id)
                continue;
            if (keepIds != null && !keepIds.Contains(kv.Key))
                toRemove.Add(kv.Key);
        }
        for (int i = 0; i < toRemove.Count; i++)
            RemoveResidentBasinOnWorker(toRemove[i]);
        if (toRemove.Count > 0)
            PruneEvictedSnapshotsOnWorker();

        while (TotalResidentStorageBytes() > maxResidentStorageBytes && _residentBasins.Count > 1)
        {
            UnifiedSubBasinId farthestId = default;
            double farthestDistSq = -1.0;
            bool found = false;
            foreach (var kv in _residentBasins)
            {
                if (_primaryBasin != null && kv.Key == _primaryBasin.Descriptor.Id)
                    continue;
                double dSq = kv.Value.DistanceSqToPoint(playerXMeters, playerZMeters);
                if (dSq > farthestDistSq)
                {
                    farthestDistSq = dSq;
                    farthestId = kv.Key;
                    found = true;
                }
            }
            if (!found)
                break;
            PageOutOnWorker(farthestId, keepIds);
        }
        TrimCpuPagesOnWorker(keepIds);
    }

    private ResidentSubBasin LoadSubBasinOnWorker(
        UnifiedBasinStaticGrid staticGrid,
        UnifiedCell2mDynamic[]? initialState,
        bool makePrimary,
        bool clearOthers)
    {
        ThrowIfDisposed();
        if (clearOthers)
            FreeAllBasinsOnWorker();
        else
            EvictSingleBasinOnWorker(staticGrid.Descriptor.Id);

        return LoadPreparedOnWorker(PrepareWatershed(staticGrid, initialState), makePrimary, clearOthers, null);
    }

    // Keep even debug JIT temporaries for the source grid off the caller's
    // stack before allocating the device-resident winter fields.
    [MethodImpl(MethodImplOptions.NoInlining)]
    private static PreparedWatershed PrepareFreshWatershed(Func<UnifiedBasinStaticGrid> assemble)
        => PrepareWatershed(assemble(), null);

    private static PreparedWatershed PrepareWatershed(UnifiedBasinStaticGrid staticGrid, UnifiedCell2mDynamic[]? initialState)
    {
        UnifiedSubBasinDescriptor desc = staticGrid.Descriptor;
        int width = desc.GridWidth;
        int height = desc.GridHeight;
        int cellCount = staticGrid.Count;
        int tilesX = (width + UnifiedWatershedConstants.TileSize - 1) / UnifiedWatershedConstants.TileSize;
        int tilesZ = (height + UnifiedWatershedConstants.TileSize - 1) / UnifiedWatershedConstants.TileSize;
        int tileCount = tilesX * tilesZ;

        var cpuStatics = new GpuStaticCell[cellCount];
        var outlets = new bool[cellCount];
        foreach (var face in desc.OutletFaces)
            outlets[staticGrid.Pack(face.LogicalCell)] = true;
        Parallel.For(0, cellCount, i =>
        {
            UnifiedCell2mStatic c = staticGrid.GetCell(i);
            uint flags = (c.InBasin ? 1u : 0u) | (outlets[i] ? 2u : 0u);
            cpuStatics[i] = new GpuStaticCell
            {
                ElevAslMeters = (float)c.ElevAslMeters.Meters().ToDisplayDouble(),
                RegolithDepthMeters = (float)c.RegolithDepthMeters.Meters().ToDisplayDouble(),
                D50Meters = (float)c.D50Meters.Meters().ToDisplayDouble(),
                PackedNormShade = PackNormShade(
                    (float)c.NormalXFrac.ToDisplayDouble(),
                    (float)c.NormalZFrac.ToDisplayDouble(),
                    (float)c.CanopyShadeFrac.ToDisplayDouble()),
                PackedBioFlags = PackBioFlags(
                    (float)c.TreeLai.Index().ToDisplayDouble(),
                    (float)c.RootDepthMeters.Meters().ToDisplayDouble(),
                    (float)c.CanopySnowPassFrac.ToDisplayDouble(),
                    flags),
            };
        });

        // Reduce continuous block positions before quantization. Preserve the shallow
        // frontal width and the fully submerged projected area (apart from pi/4).
        var projections = new Dictionary<int, (double WidthMeters, double WidthHeightM2)>();
        foreach (var block in staticGrid.SurfaceBlocks)
        {
            if (!staticGrid.Descriptor.TryWorldToCell(block.XMeters, block.ZMeters, out int col, out int row))
                continue;
            int index = staticGrid.Pack(row * width + col);
            if (index < 0)
                continue;
            double diameterMeters = 2.0 * block.RadiusMeters.Meters().ToDisplayDouble();
            double heightMeters = block.ExposedHeightMeters.Meters().ToDisplayDouble();
            if (diameterMeters <= 0.0 || heightMeters <= 0.0)
                continue;
            projections.TryGetValue(index, out var sum);
            projections[index] = (sum.WidthMeters + diameterMeters, sum.WidthHeightM2 + diameterMeters * heightMeters);
        }
        // Log bins [D] reserve zero width for a bare bed. Bits 26..28 carry
        // total width (1/8..8 m), 29..31 width-weighted height (1/16..8 m).
        foreach (var (index, sum) in projections)
        {
            double effectiveHeightMeters = sum.WidthHeightM2 / sum.WidthMeters;
            int widthCode = Math.Clamp(4 + (int)Math.Round(Math.Log2(sum.WidthMeters)), 1, 7);
            int heightCode = Math.Clamp(4 + (int)Math.Round(Math.Log2(effectiveHeightMeters)), 0, 7);
            cpuStatics[index].PackedBioFlags |= ((uint)widthCode << 26) | ((uint)heightCode << 29);
        }

        var initDyn = initialState == null ? null : new GpuDynCell[cellCount];
        byte[]? bedBytes = initialState == null ? null : new byte[checked(BedDeltaLayout.HeaderBytes(cellCount))];
        var initTileFlags = new uint[tileCount];
        if (initialState != null)
        {
            Span<float> columns = MemoryMarshal.Cast<byte, float>(bedBytes.AsSpan());
            int copyLen = Math.Min(cellCount, initialState.Length);
            for (int i = 0; i < copyLen; i++)
            {
                UnifiedCell2mDynamic d = initialState[i];
                columns[BedDeltaLayout.IceThicknessWordIndex(cellCount, i)] = (float)d.IceThicknessMeters.Meters().ToDisplayDouble();
                float surfH = (float)d.SurfaceDepthMeters.Meters().ToDisplayDouble();
                float qx = (float)d.QxM2PerSec.M2PerSec().ToDisplayDouble();
                float qz = (float)d.QzM2PerSec.M2PerSec().ToDisplayDouble();
                initDyn![i] = new GpuDynCell
                {
                    SnowWaterEquivMeters = (float)d.SnowWaterEquivalentMeters.Meters().ToDisplayDouble(),
                    SoilWater = (float)d.SoilWaterMeters.Meters().ToDisplayDouble(),
                    SurfaceDepth = surfH,
                    CumInfil = (float)d.CumInfilMeters.Meters().ToDisplayDouble(),
                    QxE = qx,
                    QzS = qz,
                    CanopyStore = (float)d.CanopyStoreMeters.Meters().ToDisplayDouble(),
                    LossAccum = (float)d.LossAccumMeters.Meters().ToDisplayDouble(),
                };
                if (surfH > 0f || qx != 0f || qz != 0f)
                {
                    int logical = staticGrid.Logical(i);
                    int x = logical % width;
                    int y = logical / width;
                    initTileFlags[(y >> 4) * tilesX + (x >> 4)] = 1u;
                }
            }
        }

        return new PreparedWatershed(
            desc,
            cpuStatics,
            initDyn,
            ToBytes(initTileFlags),
            ChannelHypsometry.Pack(staticGrid, cpuStatics),
            bedBytes,
            staticGrid.Directory);
    }

    private ResidentSubBasin LoadPreparedOnWorker(
        PreparedWatershed input,
        bool makePrimary,
        bool clearOthers,
        SeasonalStart? start)
    {
        var desc = input.Descriptor;
        ResidentSubBasin b = CreateResidentBasinBuffersOnWorker(
            desc,
            input.Statics,
            input.Dynamics,
            input.TileFlags,
            input.Profiles,
            input.Bed,
            directory: input.Directory,
            start: start);

        _residentBasins[desc.Id] = b;
        _residentIdSet[desc.Id] = 1;
        ResidentSubBasin? prevPrimary = _primaryBasin;
        if (makePrimary || _primaryBasin == null)
        {
            PublishPrimary(b);
            Volatile.Write(ref _primaryTotalTileCount, b.TileCount);
        }
        bool switchedPrimary = !ReferenceEquals(prevPrimary, _primaryBasin);
        RecalcVramStatsOnWorker();
        if (clearOthers || (_activeOnly && switchedPrimary))
            WithdrawAllPublicationsOnWorker();
        else
            WithdrawPublishedBasinOnWorker(desc.Id);
        return b;
    }

    private ResidentSubBasin CreateResidentBasinBuffersOnWorker(
        UnifiedSubBasinDescriptor desc,
        GpuStaticCell[] cpuStatics,
        GpuDynCell[]? dynamics,
        byte[] tileFlagsBytes,
        uint[] profiles,
        byte[]? bedDelta = null,
        WetSnapshot? wet = null,
        int[]? directory = null,
        SeasonalStart? start = null,
        MappedSnapshotFile? image = null,
        bool clearDynamics = true)
    {
        double dx = UnifiedWatershedConstants.CellSizeMeters.Meters().ToDisplayDouble();
        double ox = desc.OriginXMeters.Meters().ToDisplayDouble();
        double oz = desc.OriginZMeters.Meters().ToDisplayDouble();
        int w = desc.GridWidth;
        int h = desc.GridHeight;
        int tilesX = (w + UnifiedWatershedConstants.TileSize - 1) / UnifiedWatershedConstants.TileSize;
        int tilesZ = (h + UnifiedWatershedConstants.TileSize - 1) / UnifiedWatershedConstants.TileSize;
        int tileCount = tilesX * tilesZ;

        var b = new ResidentSubBasin
        {
            Descriptor = desc,
            CpuStatics = cpuStatics,
            OriginX = ox,
            OriginZ = oz,
            MaxX = ox + w * dx,
            MaxZ = oz + h * dx,
            Width = w,
            Height = h,
            CellCount = cpuStatics.Length,
            TilesX = tilesX,
            TilesZ = tilesZ,
            TileCount = tileCount,
            CurrBuf = 0,
            PrevBuf = 1,
        };

        try
        {
            VulkanComputeDevice vk = _vk!;
            b.Profiles = profiles;
            b.InitializeDirectory(directory ?? Array.Empty<int>());
            b.DatumMeters = ComputeBasinDatumMeters(cpuStatics, out int owned);

            var terrain = TerrainUpload.Plan(cpuStatics);
            var relief = ChannelHypsometry.HydraulicRelief(profiles, b.CellCount);
            using var plan = PlanStorage(b, owned, bedDelta, image, wet?.ActiveCells ?? 0, start.HasValue, terrain.Bytes, 4UL * (ulong)relief.Length);

            b.BufProfiles = CreateArray(relief);
            b.TerrainStride = terrain.Stride;
            b.BufStatic = terrain.Upload(vk, cpuStatics);
            InitializeSlotStorage(b, bedDelta, image);
            b.BufDirectory = CreateArray(b.PageTable());

            ulong dynamicBytes = (ulong)b.CellCount * (ulong)Marshal.SizeOf<GpuDynCell>();
            for (int i = 0; i < 2; i++)
            {
                bool shared = start is null && dynamicBytes > (ulong)Array.MaxLength;
                ulong clearBytes = clearDynamics && image == null ? dynamicBytes : 0UL;
                b.BufDyn[i] = dynamics == null
                    ? CreateClearedStorageBuffer(dynamicBytes, clearBytes, shared)
                    : CreateArray(dynamics, shared);
                if (image != null)
                    image.Restore(this, image.Dynamic, (long)dynamicBytes, b.BufDyn[i]!);
            }

            // Merge in-basin flags once on CPU before creating BufTileFlags (eliminates duplicate upload).
            var inBasinList = new List<uint>(tileCount);
            var inBasinFlags = new uint[tileCount];
            uint[] mergedFlags = FromBytes<uint>(tileFlagsBytes);
            for (int i = 0; i < b.CellCount; i++)
            {
                if ((cpuStatics[i].PackedBioFlags & InBasinFlagBit) == 0u)
                    continue;
                int logical = b.ToGridIndex(i);
                int tx = (logical % w) >> 4, tz = (logical / w) >> 4;
                int tile = tz * tilesX + tx;
                if (inBasinFlags[tile] != 0u)
                    continue;
                inBasinList.Add(((uint)tz << 16) | (uint)tx);
                inBasinFlags[tile] = 4u;
                mergedFlags[tile] |= 4u;
            }

            uint tileBytes = (uint)tileCount * 4u;
            b.InBasinTileCount = (uint)inBasinList.Count;
            b.InBasinTileFlagsBytes = ToBytes(inBasinFlags);
            b.BufTileFlags = vk.CreateStorageBuffer(tileBytes, MemoryMarshal.AsBytes(mergedFlags.AsSpan()));
            b.BufTileList = CreateClearedStorageBuffer(tileBytes + 4u, 4UL);

            uint[] inBasinArr = inBasinList.Count > 0 ? inBasinList.ToArray() : new uint[1];
            b.BufInBasinTiles = vk.CreateStorageBuffer(
                (ulong)inBasinArr.Length * sizeof(uint),
                MemoryMarshal.AsBytes(inBasinArr.AsSpan()));

            // Climate accumulation is expanded only during an explicit BuildClimateSummary2mGpu pass.
            b.BufClimateAccum = vk.CreateStorageBuffer(16UL);
            b.BufLoss = CreateClearedStorageBuffer(
                (ulong)LossBytes(b.CellCount),
                (ulong)LossBytes(b.CellCount),
                preferHost: start is null && dynamicBytes > (ulong)Array.MaxLength);

            byte[] outletBytes = BuildOutletOutflowBytes(desc);
            b.BufOutletOutflow = vk.CreateStorageBuffer((ulong)outletBytes.Length, outletBytes);

            b.BufVertParams = vk.CreateStorageBuffer((ulong)(Marshal.SizeOf<GpuVertParams>() + WeatherRows(b) * WeatherColumns(b) * 32));
            b.BufSurfaceFlowParams = vk.CreateStorageBuffer(AdaptiveSurfaceFlowParamsBytes);
            var tileParams = new GpuUint4 { A = (uint)tilesX, B = (uint)tilesZ };
            b.BufTileParams = vk.CreateStorageBuffer(
                16UL,
                MemoryMarshal.AsBytes(MemoryMarshal.CreateReadOnlySpan(ref tileParams, 1)));
            b.BufClipParams = vk.CreateStorageBuffer(ClipParamsBytes);

            BindVerticalFields(b);
            void BeginRouting()
            {
                if (start.HasValue && dynamicBytes > (ulong)Array.MaxLength)
                {
                    // Migrate oversized dynamic/loss fields to host-visible backing after seasonal spin-up.
                    for (int i = 0; i < 2; i++)
                    {
                        var shared = vk.CreateStorageBuffer(dynamicBytes, preferHost: true);
                        try
                        {
                            vk.BufferCopy(b.BufDyn[i]!, shared, 0UL, 0UL, dynamicBytes);
                            vk.SubmitAndSync();
                        }
                        catch
                        {
                            vk.FreeBuffer(shared);
                            throw;
                        }
                        vk.FreeBuffer(b.BufDyn[i]);
                        b.BufDyn[i] = shared;
                    }
                    var loss = vk.CreateStorageBuffer((ulong)LossBytes(b.CellCount), preferHost: true);
                    try
                    {
                        vk.BufferCopy(b.BufLoss, loss, 0UL, 0UL, (ulong)LossBytes(b.CellCount));
                        vk.SubmitAndSync();
                    }
                    catch
                    {
                        vk.FreeBuffer(loss);
                        throw;
                    }
                    vk.FreeBuffer(b.BufLoss);
                    b.BufLoss = loss;
                    BindVerticalFields(b);
                }
                PrepareAdaptiveStorage(b, wet?.ActiveCells ?? 0);
                wet?.Upload(this, b);
                CountStorage(b);
                CreateBasinDescriptorSetsOnWorker(b);
            }

            if (start is { } climate)
            {
                int days = (climate.TargetDayOfYear - climate.StartDayOfYear + 365) % 365;
                RunSeasonalSpinupOnWorker(
                    b,
                    climate.Weather,
                    climate.StartDayOfYear,
                    days,
                    climate.TargetHourOfDay,
                    readbackClimateSummary: false,
                    runStage2CanonicalSurfaceFlow: climate.RunStage2,
                    targetWorldTimeSec: climate.WorldTimeSeconds,
                    beginRouting: BeginRouting);
            }
            else
            {
                BeginRouting();
            }
            return b;
        }
        catch
        {
            FreeSingleBasinOnWorker(b);
            throw;
        }
    }

    private static float ComputeBasinDatumMeters(ReadOnlySpan<GpuStaticCell> cpuStatics, out int inBasinCount)
    {
        inBasinCount = 0;
        double sumElev = 0.0;
        foreach (ref readonly var cell in cpuStatics)
        {
            if ((cell.PackedBioFlags & InBasinFlagBit) != 0u)
            {
                inBasinCount++;
                sumElev += cell.ElevAslMeters;
            }
        }
        return inBasinCount > 0 ? MathF.Floor((float)(sumElev / inBasinCount)) : 0f;
    }

    private void BindVerticalFields(ResidentSubBasin b)
    {
        var vk = _vk!;
        for (int src = 0; src < 2; src++)
        {
            int dst = 1 - src;
            vk.FreeDescriptorSet(b.DescriptorSetVertical[src, dst]);
            b.DescriptorSetVertical[src, dst] = vk.CreateDescriptorSet(
                _pipelineVerticalWeather!,
                b.BufStatic!,
                b.BufDyn[src]!,
                b.BufDyn[dst]!,
                b.BufVertParams!,
                b.BufTileFlags!,
                b.BufClimateAccum!,
                b.BufInBasinTiles!,
                b.BufBedDelta!,
                b.BufDirectory!,
                b.BufLoss!,
                _groundClock!);
        }
    }

    private void CreateBasinDescriptorSetsOnWorker(ResidentSubBasin b)
    {
        VulkanComputeDevice vk = _vk!;

        for (int bank = 0; bank < 2; bank++)
        {
            int nextBank = 1 - bank;
            b.DescriptorSetBedload[bank] = vk.CreateDescriptorSet(
                _pipelineBedload[0]!,
                b.BufStatic!,            // 0: terrain
                b.BufSurfaceFlowParams!, // 1: SurfaceFlowParams (80 B)
                b.BufDirectory!,         // 2: watershed_pages
                b.BufProfiles!,          // 3: ChannelHypsometry relief
                b.BufBedDelta!,          // 4: mobile bed header + 64 B patches
                b.BufOutletOutflow!,     // 5: Outlet[]
                b.BufCells[bank]!,       // 6: active cells
                b.BufCellDirectory[bank]!, // 7: parent directory
                b.BufParentWork!,        // 8: 24 B per-parent working soil
                b.BufAdaptiveCtrl!,      // 9: AdaptiveControl
                b.BufBedDonor!,          // 10: bedDonorList[]
                b.BufBedGather!,         // 11: bedGatherList[]
                b.BufBedStamps!,         // 12: bedStamps[]
                b.BufBedStrips!);        // 13: cross-parent 16-float sediment strips

            for (int dynCurr = 0; dynCurr < 2; dynCurr++)
            {
                int dynOther = 1 - dynCurr;
                b.DescriptorSetSurfaceFlow[bank, dynCurr] = vk.CreateDescriptorSet(
                    _pipelineSurfaceFlow[0]!,
                    b.BufStatic!,              // 0: terrain
                    b.BufDyn[dynCurr]!,        // 1: current 2m dynamic state
                    b.BufLoss!,                // 2: loss ledger (used by surface_utils OutletCredit)
                    b.BufSurfaceFlowParams!,   // 3: SurfaceFlowParams (80 B)
                    b.BufDirectory!,           // 4: watershed_pages
                    b.BufOutletOutflow!,       // 5: Outlet[]
                    b.BufProfiles!,            // 6: ChannelHypsometry relief
                    b.BufBedDelta!,            // 7: mobile bed header + 64 B patches
                    b.BufCells[bank]!,         // 8: compact 64 B active cells
                    b.BufCellDirectory[bank]!, // 9: 4 B per-parent directory (lvl3|reserved3|baseId26)
                    b.BufFineParents!,         // 10: W0/W1 parents for SoilReduce
                    b.BufParentWork!,          // 11: 24 B per-parent soil/supply working state
                    b.BufAdaptiveCtrl!,        // 12: 176 B AdaptiveControl (indirect)
                    b.BufBedDonor!,            // 13: stress-compacted bedload donor parents
                    b.BufBedGather!,           // 14: deduplicated bedload gather parents
                    b.BufBedStamps!,           // 15: donor/gather bedEpoch stamps
                    b.BufTileFlags!,           // 16: 16x16 parent tile flags
                    b.BufReclassParents!,      // 17: compacted active parent indices
                    b.BufReclassCtrl!);        // 18: compact reclassify/sync indirect control

                b.DescriptorSetReclassify[bank, dynCurr] = vk.CreateDescriptorSet(
                    _pipelineReclassEval[0]!,
                    b.BufStatic!,                  // 0: terrain
                    b.BufSurfaceFlowParams!,       // 1: SurfaceFlowParams (80 B)
                    b.BufDirectory!,               // 2: watershed_pages
                    b.BufProfiles!,                // 3: ChannelHypsometry relief
                    b.BufBedDelta!,                // 4: mobile bed header + patches
                    b.BufDyn[dynCurr]!,            // 5: current 2m dynamic state
                    b.BufDyn[dynOther]!,           // 6: retired 2m dynamic state (signed interval supply)
                    b.BufCells[bank]!,             // 7: cellsCur
                    b.BufCellDirectory[bank]!,     // 8: dirCur
                    b.BufCells[nextBank]!,         // 9: cellsNext
                    b.BufCellDirectory[nextBank]!, // 10: dirNext
                    b.BufParentWork!,              // 11: ParentWork (24 B/parent)
                    b.BufParentClass!,             // 12: ParentClass (16 B/parent)
                    b.BufAdaptiveCtrl!,            // 13: AdaptiveControl (176 B)
                    b.BufFineParents!,             // 14: FineParents
                    b.BufReclassParents!,          // 15: compacted active parent indices
                    b.BufReclassBlocks!,           // 16: 8x8 block stamps + candidate + supercell lists
                    b.BufReclassCtrl!,             // 17: compact reclassify indirect control
                    b.BufTileList!);               // 18: active + halo 16x16 tile list for sparse initMode

                b.DescriptorSetLive[bank, dynCurr] = vk.CreateDescriptorSet(
                    _pipelineLive!,
                    b.BufDyn[dynCurr]!,        // 0: Dyn
                    b.BufBedDelta!,            // 1: Bed
                    _bufLive!,                 // 2: Display output
                    b.BufDirectory!,           // 3: watershed_pages
                    b.BufCells[bank]!,         // 4: active cells
                    b.BufCellDirectory[bank]!, // 5: parent directory
                    b.BufParentWork!,          // 6: live ParentWork
                    b.BufAdaptiveCtrl!);       // 7: AdaptiveControl

                // Indexed by [bank, prevDyn] where currDyn = 1 - prevDyn.
                b.DescriptorSetPackClipmap[bank, dynCurr] = vk.CreateDescriptorSet(
                    _pipelinePackClipmap!,
                    b.BufStatic!,              // 0: terrain
                    b.BufDyn[dynCurr]!,        // 1: dyn_prev
                    b.BufDyn[dynOther]!,       // 2: dyn_curr
                    _bufClipmapHalf!,          // 3: RGBA16F clipmap output
                    b.BufClipParams!,          // 4: ClipParams
                    b.BufBedDelta!,            // 5: Bed
                    b.BufDirectory!,           // 6: watershed_pages
                    b.BufCells[bank]!,         // 7: active cells
                    b.BufCellDirectory[bank]!, // 8: parent directory
                    b.BufParentWork!);         // 9: live ParentWork
            }
        }

        b.DescriptorSetResetOutlets = vk.CreateDescriptorSet(_pipelineResetOutlets!, b.BufOutletOutflow!);
        b.DescriptorSetBuildTiles = vk.CreateDescriptorSet(
            _pipelineBuildTiles!,
            b.BufTileFlags!,
            b.BufTileList!,
            b.BufTileParams!);
    }

    private static byte[] BuildOutletOutflowBytes(UnifiedSubBasinDescriptor desc)
    {
        var outlets = new uint[checked(OutletWords * Math.Max(1, desc.OutletFaces.Count))];
        for (int index = 0; index < desc.OutletFaces.Count; index++)
        {
            var face = desc.OutletFaces[index];
            int offsetWords = index * OutletWords;
            outlets[offsetWords] = (uint)face.LogicalCell;
            outlets[offsetWords + 4] = unchecked((uint)face.StepX);
            outlets[offsetWords + 5] = unchecked((uint)face.StepZ);
            outlets[offsetWords + 6] = BitConverter.SingleToUInt32Bits((float)(face.ControlAslMeters?.Meters().ToDisplayDouble() ?? 0.0));
            outlets[offsetWords + 7] = BitConverter.SingleToUInt32Bits((float)face.ControlDistanceMeters.Meters().ToDisplayDouble());
        }
        return ToBytes(outlets);
    }

    /// <summary>
    /// Fast GPU-only zero clear of dynamic state + wet tile flags on all resident basins (~0.5 ms in GPU memory).
    /// </summary>
    public void ResetDynamicStateToZero()
    {
        lock (_queueLock)
        {
            _hasPendingLiveRequest = false;
            _pendingLiveRequest = default;
            _pendingLiveHandler = null;
        }
        RunOnGpuThread(() =>
        {
            VulkanComputeDevice vk = _vk!;
            EnsurePrimaryBasinOnWorker();
            WithdrawAllPublicationsOnWorker();
            _pages.Clear();
            _editedBasins.Clear();
            _unpublishedTerrainInput = false;

            foreach (ResidentSubBasin b in _residentBasins.Values)
            {
                ulong dynBytes = (ulong)b.CellCount * (ulong)Marshal.SizeOf<GpuDynCell>();
                uint tileBytes = (uint)b.TileCount * 4u;
                for (int i = 0; i < 2; i++)
                {
                    vk.BufferClear(b.BufDyn[i]!, 0UL, dynBytes);
                    vk.BufferClear(b.BufCellDirectory[i]!, 0UL, 4UL * (ulong)b.CellCount);
                }
                vk.BufferClear(b.BufLoss!, 0UL, (ulong)LossBytes(b.CellCount));
                vk.BufferClear(b.BufBedDelta!, 0UL, (ulong)BedDeltaLayout.HeaderBytes(b.CellCount));
                vk.BufferClear(b.BufParentWork!, 0UL, AdaptiveParentWorkBytes * (ulong)b.CellCount);
                vk.BufferClear(b.BufParentClass!, 0UL, AdaptiveParentClassBytes * (ulong)b.CellCount);
                vk.BufferClear(b.BufBedStamps!, 0UL, AdaptiveBedStampBytes * (ulong)b.CellCount);
                vk.BufferClear(b.BufAdaptiveCtrl!, 0UL, AdaptiveControlBytes);
                ulong blockCount8 = Math.Max(1UL, (ulong)((b.Width + 7) >> 3) * (ulong)((b.Height + 7) >> 3));
                vk.BufferClear(b.BufReclassBlocks!, 0UL, 4UL * blockCount8);
                vk.BufferClear(b.BufReclassCtrl!, 0UL, AdaptiveReclassControlBytes);
                vk.BufferClear(b.BufTileList!, 0UL, 4UL);
                if (b.InBasinTileFlagsBytes != null && b.InBasinTileFlagsBytes.Length == tileBytes)
                    vk.BufferUpdate(b.BufTileFlags!, 0UL, b.InBasinTileFlagsBytes);
                else
                    vk.BufferClear(b.BufTileFlags!, 0UL, tileBytes);
                vk.BufferUpdate(b.BufOutletOutflow!, 0UL, BuildOutletOutflowBytes(b.Descriptor));

                b.Published = null;
                b.LastCanonicalMinute = 0L;
                b.LastSeasonalGroundwaterSubstepSeconds = 0f;
                b.History = null;
                b.InputCursor = 0;
                b.AwaitingInput = false;
                b.CurrBuf = 0;
                b.PrevBuf = 1;
                b.ActiveBank = 0;
                b.ParentClassInitialized = false;
                b.BedEpoch = 0u;
                Volatile.Write(ref b.ActiveCellsCount, 0);
            }
            vk.SubmitAndSync();
        });
    }

    private static uint PackNormShade(float nx, float nz, float shade)
    {
        int inx = Math.Clamp((int)MathF.Round(nx * 127f), -127, 127);
        int inz = Math.Clamp((int)MathF.Round(nz * 127f), -127, 127);
        uint b0 = (uint)(inx & 0xFF);
        uint b1 = (uint)(inz & 0xFF);
        uint b2 = (uint)Math.Clamp((int)MathF.Round(shade * 255f), 0, 255);
        return b0 | (b1 << 8) | (b2 << 16);
    }

    private static uint PackBioFlags(float lai, float rootDepthMeters, float snowPassFrac, uint flags)
    {
        uint b0 = (uint)Math.Clamp((int)MathF.Round(lai / 8.0f * 255f), 0, 255);
        uint b1 = (uint)Math.Clamp((int)MathF.Round(rootDepthMeters / 2.5f * 255f), 0, 255);
        uint b2 = (uint)Math.Clamp((int)MathF.Round(snowPassFrac * 255f), 0, 255);
        uint b3 = flags & 0xFFu;
        return b0 | (b1 << 8) | (b2 << 16) | (b3 << 24);
    }
}
