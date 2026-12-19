using System;
using System.Collections.Generic;
using System.Runtime.ExceptionServices;
using System.Runtime.InteropServices;
using System.Threading;
using MikeSurvival.Model;

namespace MikeSurvival.GpuCompute;

public sealed partial class GpuWatershedCompute
{
    public void ThrowIfBackgroundFaulted()
    {
        _routingFault?.Throw();
        ExceptionDispatchInfo? fault = _backgroundFault;
        if (fault != null)
            fault.Throw();
    }

    private void GpuWorkerLoop()
    {
        try
        {
            _vk = new VulkanComputeDevice(_budget);
            DeviceName = $"{_vk.VendorName} / {_vk.DeviceName}";
            _supportsSparseStorage = _vk.SupportsSparseBuffers;
            CompileAllShadersOnWorker();

            uint clipBytes = (uint)(ClipmapSizePx * ClipmapSizePx * 8);
            _bufClipmapHalf = _vk.CreateStorageBuffer(clipBytes);
            _bufClipClear = _vk.CreateStorageBuffer(clipBytes, s_clipmapSentinelClearBytes);
            _bufLive = _vk.CreateStorageBuffer(LiveBytes);
            _groundClock = _vk.CreateStorageBuffer(GroundClockBytes, indirect: true);
            _sharedStagingVramBytes = (long)(_bufClipmapHalf.LocalBytes + _bufClipClear.LocalBytes
                + _bufLive.LocalBytes + _groundClock.LocalBytes);
            RecalcVramStatsOnWorker();
        }
        catch (Exception ex)
        {
            _initError = ExceptionDispatchInfo.Capture(ex);
            CleanupAllResourcesOnWorker();
            _initReady.Set();
            return;
        }

        _initReady.Set();

        try
        {
            while (true)
            {
                SyncWorkItem? syncItem = null;
                bool runLive = false;
                CoalescedLiveRequest liveReq = default;
                Action<CoalescedLiveRequest>? liveHandler = null;

                lock (_queueLock)
                {
                    // Check disposal FIRST so Dispose() never blocks waiting on queued work or leaks Vulkan resources.
                    if (Volatile.Read(ref _disposed) != 0)
                        break;

                    if (_syncQueue.Count > 0)
                    {
                        syncItem = _syncQueue.Dequeue();
                    }
                    else if (_hasPendingLiveRequest)
                    {
                        runLive = true;
                        liveReq = _pendingLiveRequest;
                        liveHandler = _pendingLiveHandler;
                        _hasPendingLiveRequest = false;
                        _pendingLiveRequest = default;
                        _pendingLiveHandler = null;
                    }
                    else
                    {
                        _wakeEvent.Reset();
                    }
                }

                if (syncItem != null)
                {
                    _budget?.BeginForegroundRequest();
                    try
                    {
                        _routingFault?.Throw();
                        syncItem.Work();
                    }
                    catch (Exception ex)
                    {
                        syncItem.Captured = ExceptionDispatchInfo.Capture(ex);
                    }
                    finally
                    {
                        _budget?.EndForegroundRequest();
                        syncItem.Done.Set();
                    }
                    continue;
                }

                if (runLive)
                {
                    _budget?.BeginForegroundRequest();
                    try
                    {
                        _routingFault?.Throw();
                        liveHandler?.Invoke(liveReq);
                    }
                    catch (Exception ex)
                    {
                        _backgroundFault = ExceptionDispatchInfo.Capture(ex);
                    }
                    finally
                    {
                        _budget?.EndForegroundRequest();
                    }
                    continue;
                }

                _wakeEvent.Wait();
            }
        }
        finally
        {
            List<SyncWorkItem>? abandoned = null;
            lock (_queueLock)
            {
                Volatile.Write(ref _disposed, 1);
                _hasPendingLiveRequest = false;
                _pendingLiveRequest = default;
                _pendingLiveHandler = null;
                if (_syncQueue.Count > 0)
                {
                    abandoned = new List<SyncWorkItem>(_syncQueue.Count);
                    while (_syncQueue.Count > 0)
                        abandoned.Add(_syncQueue.Dequeue());
                }
            }
            if (abandoned != null)
            {
                for (int i = 0; i < abandoned.Count; i++)
                {
                    abandoned[i].Captured = ExceptionDispatchInfo.Capture(
                        new ObjectDisposedException(nameof(GpuWatershedCompute)));
                    abandoned[i].Done.Set();
                }
            }
            CleanupAllResourcesOnWorker();
        }
    }

    private void RunOnGpuThread(Action action)
    {
        ThrowIfDisposed();
        if (Thread.CurrentThread == _gpuThread)
        {
            action();
            return;
        }

        using var done = new ManualResetEventSlim(false);
        var item = new SyncWorkItem(action, done);
        lock (_queueLock)
        {
            if (Volatile.Read(ref _disposed) != 0)
                throw new ObjectDisposedException(nameof(GpuWatershedCompute));
            _syncQueue.Enqueue(item);
            Monitor.Pulse(_queueLock);
            _wakeEvent.Set();
        }
        done.Wait();
        item.Captured?.Throw();
    }

    private T RunOnGpuThread<T>(Func<T> func)
    {
        T result = default!;
        RunOnGpuThread(() => { result = func(); });
        return result;
    }

    /// <summary>
    /// Non-blocking submission of a merged, coalesced live-play request onto the <c>Watershed2m-GPU</c> worker thread.
    /// Merges <see cref="CoalescedLiveRequest.DeltaMinutes"/> (preserving earliest start minute) and ORs resident-sync,
    /// publication, and clipmap flags so no tick or synchronization flag is ever dropped.
    /// </summary>
    public void PostCoalescedLiveRequest(in CoalescedLiveRequest request, Action<CoalescedLiveRequest> handler)
    {
        if (handler == null)
            return;

        lock (_queueLock)
        {
            if (Volatile.Read(ref _disposed) != 0)
                return;

            if (!_hasPendingLiveRequest)
            {
                _pendingLiveRequest = request;
                _hasPendingLiveRequest = true;
            }
            else
            {
                int prevDelta = _pendingLiveRequest.DeltaMinutes;
                long prevStart = _pendingLiveRequest.StartMinuteForTick;
                int addDelta = request.DeltaMinutes;
                long mergedStart = prevDelta > 0
                    ? (addDelta > 0 ? Math.Min(prevStart, request.StartMinuteForTick) : prevStart)
                    : request.StartMinuteForTick;

                _pendingLiveRequest = new CoalescedLiveRequest
                {
                    WorldX = request.WorldX,
                    WorldZ = request.WorldZ,
                    InterpAlpha = request.InterpAlpha,
                    DeltaMinutes = prevDelta + addDelta,
                    StartMinuteForTick = mergedStart,
                    SyncResidents = _pendingLiveRequest.SyncResidents || request.SyncResidents,
                    PublishHydrology = _pendingLiveRequest.PublishHydrology || request.PublishHydrology,
                    DoClip = _pendingLiveRequest.DoClip || request.DoClip,
                    BypassCache = _pendingLiveRequest.BypassCache || request.BypassCache,
                    Terrain = request.Terrain,
                };
            }

            _pendingLiveHandler = handler;
            if (request.DeltaMinutes > 0)
                Monitor.Pulse(_queueLock);
            _wakeEvent.Set();
        }
    }

    /// <summary>
    /// Main-thread non-blocking check for the newest composited 512 m RGBA16F clipmap snapshot produced by
    /// <c>Watershed2m-GPU</c>. Returns <c>true</c> when a newer revision is available.
    /// </summary>
    public bool TryConsumeLatestLiveClipmap(out LiveClipmapSnapshot? snapshot)
    {
        ThrowIfBackgroundFaulted();
        LiveClipmapSnapshot? snap = _latestClipmapSnapshot;
        if (snap == null || snap.Revision <= _lastConsumedClipmapRevision)
        {
            snapshot = null;
            return false;
        }

        _lastConsumedClipmapRevision = snap.Revision;
        snapshot = snap;
        return true;
    }

    // One descriptor layout per pipeline family lets passes share descriptor sets without rebinding layouts.
    // Fixing each stage/phase at compile time keeps register and GPU shared-memory usage minimal per kernel.
    private static void AddSpecializedSpecs(
        List<VulkanComputeDevice.ComputeShaderSpec> specs,
        string glsl,
        string macroName,
        string file,
        int bindingCount,
        uint pushConstantBytes,
        int count)
    {
        int firstLine = glsl.IndexOf('\n') + 1; // immediately after #version 450
        for (int i = 0; i < count; ++i)
        {
            string source = glsl.Insert(firstLine, $"#define {macroName} {i}\n");
            specs.Add(new VulkanComputeDevice.ComputeShaderSpec(source, bindingCount, pushConstantBytes, $"{file}:{i}"));
        }
    }

    private void CompileAllShadersOnWorker()
    {
        VulkanComputeDevice vk = _vk!;
        const int verticalBindings = 11;
        const int surfaceBindings = 19;
        const int bedBindings = 14;
        const int reclassBindings = 19;
        const int liveBindings = 8;
        const int clipBindings = 10;
        const uint sharedMemoryBytes = 16384u;
        vk.CheckComputeLimits(16, 16, sharedMemoryBytes, 19);

        string vertGlsl = EmbeddedShaders.Load("watershed_2m_vertical.glsl");
        string gwExplicitGlsl = EmbeddedShaders.Load("watershed_2m_groundwater.glsl");
        string gwSeasonalGlsl = EmbeddedShaders.Load("watershed_2m_gw_seasonal.glsl");
        string buildTilesGlsl = EmbeddedShaders.Load("watershed_2m_build_tiles.glsl");
        string surfaceFlowGlsl = EmbeddedShaders.Load("watershed_2m_surface_flow.glsl");
        string surfaceUtilsGlsl = EmbeddedShaders.Load("watershed_2m_surface_utils.glsl");
        string reclassEvalGlsl = EmbeddedShaders.Load("watershed_2m_reclassify_eval.glsl");
        string reclassRebuildGlsl = EmbeddedShaders.Load("watershed_2m_reclassify_rebuild.glsl");
        string reclassCleanupGlsl = EmbeddedShaders.Load("watershed_2m_reclassify_cleanup.glsl");
        string liveGlsl = EmbeddedShaders.Load("watershed_2m_live.glsl");
        string packClipGlsl = EmbeddedShaders.Load("watershed_2m_pack_clipmap.glsl");
        string bedloadGlsl = EmbeddedShaders.Load("watershed_2m_bedload.glsl");

        int gwFirstLine = gwExplicitGlsl.IndexOf('\n') + 1;
        var specs = new List<VulkanComputeDevice.ComputeShaderSpec>(40)
        {
            new(vertGlsl, verticalBindings, 0u, "watershed_2m_vertical.glsl"),
            new(gwExplicitGlsl.Insert(gwFirstLine, "#define GW_PHASE 0\n"), verticalBindings, 4u, "watershed_2m_groundwater.glsl:clock"),
            new(gwExplicitGlsl.Insert(gwFirstLine, "#define GW_PHASE 1\n"), verticalBindings, 0u, "watershed_2m_groundwater.glsl:step"),
        };
        AddSpecializedSpecs(specs, gwSeasonalGlsl, "SEASONAL_PHASE", "watershed_2m_gw_seasonal.glsl", verticalBindings, 8u, _pipelineGwSeasonal.Length);
        specs.Add(new(buildTilesGlsl, 3, 0u, "watershed_2m_build_tiles.glsl"));
        AddSpecializedSpecs(specs, surfaceFlowGlsl, "SURFACE_PHASE", "watershed_2m_surface_flow.glsl", surfaceBindings, 0u, _pipelineSurfaceFlow.Length);
        AddSpecializedSpecs(specs, surfaceUtilsGlsl, "SURFACE_UTIL_PHASE", "watershed_2m_surface_utils.glsl", surfaceBindings, 8u, _pipelineSurfaceUtils.Length);
        AddSpecializedSpecs(specs, reclassEvalGlsl, "EVAL_STAGE", "watershed_2m_reclassify_eval.glsl", reclassBindings, 12u, _pipelineReclassEval.Length);
        AddSpecializedSpecs(specs, reclassRebuildGlsl, "REBUILD_STAGE", "watershed_2m_reclassify_rebuild.glsl", reclassBindings, 12u, _pipelineReclassRebuild.Length);
        AddSpecializedSpecs(specs, reclassCleanupGlsl, "CLEANUP_STAGE", "watershed_2m_reclassify_cleanup.glsl", reclassBindings, 0u, _pipelineReclassCleanup.Length);
        specs.Add(new(liveGlsl, liveBindings, 20u, "watershed_2m_live.glsl"));
        specs.Add(new(packClipGlsl, clipBindings, 0u, "watershed_2m_pack_clipmap.glsl"));
        AddSpecializedSpecs(specs, bedloadGlsl, "BEDLOAD_PHASE", "watershed_2m_bedload.glsl", bedBindings, 0u, _pipelineBedload.Length);
        specs.Add(new(ResetOutletsGlsl, 1, 0u, "reset_outlets"));

        VulkanComputeDevice.GpuComputePipeline[] compiled = vk.CompileComputeShadersParallel(CollectionsMarshal.AsSpan(specs));
        int cursor = 0;
        _pipelineVerticalWeather = compiled[cursor++];
        _pipelineGwClock = compiled[cursor++];
        _pipelineGwExplicit = compiled[cursor++];
        for (int p = 0; p < _pipelineGwSeasonal.Length; p++) _pipelineGwSeasonal[p] = compiled[cursor++];
        _pipelineBuildTiles = compiled[cursor++];
        for (int i = 0; i < _pipelineSurfaceFlow.Length; i++) _pipelineSurfaceFlow[i] = compiled[cursor++];
        for (int i = 0; i < _pipelineSurfaceUtils.Length; i++) _pipelineSurfaceUtils[i] = compiled[cursor++];
        for (int i = 0; i < _pipelineReclassEval.Length; i++) _pipelineReclassEval[i] = compiled[cursor++];
        for (int i = 0; i < _pipelineReclassRebuild.Length; i++) _pipelineReclassRebuild[i] = compiled[cursor++];
        for (int i = 0; i < _pipelineReclassCleanup.Length; i++) _pipelineReclassCleanup[i] = compiled[cursor++];
        _pipelineLive = compiled[cursor++];
        _pipelinePackClipmap = compiled[cursor++];
        for (int i = 0; i < _pipelineBedload.Length; i++) _pipelineBedload[i] = compiled[cursor++];
        _pipelineResetOutlets = compiled[cursor++];
    }

    private ResidentSubBasin EnsurePrimaryBasinOnWorker()
    {
        ThrowIfDisposed();
        if (_primaryBasin == null)
            throw new InvalidOperationException("No watershed is loaded in GpuWatershedCompute. Call LoadSubBasin first.");
        return _primaryBasin;
    }

    private void ThrowIfDisposed()
    {
        _routingFault?.Throw();
        if (Volatile.Read(ref _disposed) != 0)
            throw new ObjectDisposedException(nameof(GpuWatershedCompute));
    }

    private void RecalcVramStatsOnWorker()
    {
        long total = _sharedStagingVramBytes;
        foreach (ResidentSubBasin b in _residentBasins.Values)
            total += b.VramBytes;
        Volatile.Write(ref _allocatedVramBytes, total);
        Volatile.Write(ref _residentCount, _residentBasins.Count);
    }

    private void RemoveResidentBasinOnWorker(UnifiedSubBasinId id)
    {
        if (!_residentBasins.TryGetValue(id, out ResidentSubBasin? b))
            return;
        _residentBasins.Remove(id);
        _residentIdSet.TryRemove(id, out _);
        WithdrawPublishedBasinOnWorker(id);
        FreeSingleBasinOnWorker(b);
        if (ReferenceEquals(_primaryBasin, b))
        {
            PublishPrimary(null);
            Volatile.Write(ref _primaryTotalTileCount, 0);
        }
        RecalcVramStatsOnWorker();
    }

    private void FreeAllBasinsOnWorker()
    {
        _activeOnly = false;
        _pages.Clear();
        _editedBasins.Clear();
        WithdrawAllPublicationsOnWorker();
        foreach (ResidentSubBasin b in _residentBasins.Values)
            FreeSingleBasinOnWorker(b);
        _residentBasins.Clear();
        _residentIdSet.Clear();
        PublishPrimary(null);
        Volatile.Write(ref _primaryTotalTileCount, 0);
        RecalcVramStatsOnWorker();
    }

    private void FreeSingleBasinOnWorker(ResidentSubBasin b)
    {
        if (_vk == null || b == null)
            return;
        for (int s = 0; s < 2; s++)
        {
            _vk.FreeDescriptorSet(b.DescriptorSetBedload[s]);
            b.DescriptorSetBedload[s] = null;
            for (int d = 0; d < 2; d++)
            {
                _vk.FreeDescriptorSet(b.DescriptorSetVertical[s, d]);
                _vk.FreeDescriptorSet(b.DescriptorSetSurfaceFlow[s, d]);
                _vk.FreeDescriptorSet(b.DescriptorSetReclassify[s, d]);
                _vk.FreeDescriptorSet(b.DescriptorSetLive[s, d]);
                _vk.FreeDescriptorSet(b.DescriptorSetPackClipmap[s, d]);
                b.DescriptorSetVertical[s, d] = null;
                b.DescriptorSetSurfaceFlow[s, d] = null;
                b.DescriptorSetReclassify[s, d] = null;
                b.DescriptorSetLive[s, d] = null;
                b.DescriptorSetPackClipmap[s, d] = null;
            }
        }
        _vk.FreeDescriptorSet(b.DescriptorSetBuildTiles);
        _vk.FreeDescriptorSet(b.DescriptorSetResetOutlets);
        b.DescriptorSetBuildTiles = null;
        b.DescriptorSetResetOutlets = null;

        foreach (var buffer in BasinBuffers(b))
            _vk.FreeBuffer(buffer);
    }

    // Use the same ownership list for accounting and release. Every descriptor
    // set references only buffers in this list.
    private static VulkanComputeDevice.GpuBuffer?[] BasinBuffers(ResidentSubBasin b) =>
    [
        b.BufStatic, b.BufBedDelta, b.BufDyn[0], b.BufDyn[1],
        b.BufCells[0], b.BufCells[1], b.BufCellDirectory[0], b.BufCellDirectory[1],
        b.BufFineParents,
        b.BufParentWork, b.BufParentClass,
        b.BufBedDonor, b.BufBedGather, b.BufBedStamps, b.BufBedStrips,
        b.BufAdaptiveCtrl,
        b.BufReclassParents, b.BufReclassBlocks, b.BufReclassCtrl,
        b.BufTileFlags, b.BufTileList, b.BufInBasinTiles,
        b.BufClimateAccum, b.BufDirectory, b.BufLoss, b.BufOutletOutflow, b.BufProfiles,
        b.BufVertParams, b.BufSurfaceFlowParams, b.BufTileParams, b.BufClipParams,
    ];

    private void CleanupAllResourcesOnWorker()
    {
        WithdrawAllPublicationsOnWorker();
        if (_vk == null)
        {
            _sharedStagingVramBytes = 0L;
            RecalcVramStatsOnWorker();
            return;
        }
        try
        {
            FreeAllBasinsOnWorker();
            _pagedClip?.Release(_vk);
            _pagedClip = null;
            _vk.FreeBuffer(_bufLive);
            _vk.FreeBuffer(_bufClipClear);
            _vk.FreeBuffer(_bufClipmapHalf);
            _vk.FreeBuffer(_groundClock);
            _bufLive = _bufClipClear = _bufClipmapHalf = _groundClock = null;

            _vk.FreePipeline(_pipelineVerticalWeather);
            _vk.FreePipeline(_pipelineGwClock);
            _vk.FreePipeline(_pipelineGwExplicit);
            foreach (var pipeline in _pipelineGwSeasonal) _vk.FreePipeline(pipeline);
            Array.Clear(_pipelineGwSeasonal);
            _vk.FreePipeline(_pipelineBuildTiles);
            foreach (var pipeline in _pipelineSurfaceFlow) _vk.FreePipeline(pipeline);
            foreach (var pipeline in _pipelineSurfaceUtils) _vk.FreePipeline(pipeline);
            foreach (var pipeline in _pipelineReclassEval) _vk.FreePipeline(pipeline);
            foreach (var pipeline in _pipelineReclassRebuild) _vk.FreePipeline(pipeline);
            foreach (var pipeline in _pipelineReclassCleanup) _vk.FreePipeline(pipeline);
            foreach (var pipeline in _pipelineBedload) _vk.FreePipeline(pipeline);
            Array.Clear(_pipelineSurfaceFlow);
            Array.Clear(_pipelineSurfaceUtils);
            Array.Clear(_pipelineReclassEval);
            Array.Clear(_pipelineReclassRebuild);
            Array.Clear(_pipelineReclassCleanup);
            Array.Clear(_pipelineBedload);
            _vk.FreePipeline(_pipelineLive);
            _vk.FreePipeline(_pipelinePackClipmap);
            _vk.FreePipeline(_pipelineResetOutlets);
            _pipelineVerticalWeather = _pipelineGwClock = _pipelineGwExplicit = null;
            _pipelineBuildTiles = _pipelineLive = _pipelinePackClipmap = _pipelineResetOutlets = null;
        }
        finally
        {
            _sharedStagingVramBytes = 0L;
            RecalcVramStatsOnWorker();
            _vk.Dispose();
            _vk = null;
        }
    }

    public void Dispose()
    {
        lock (_queueLock)
        {
            if (Volatile.Read(ref _disposed) != 0)
                return;
            Volatile.Write(ref _disposed, 1);
            Monitor.Pulse(_queueLock);
            _hasPendingLiveRequest = false;
            _pendingLiveRequest = default;
            _pendingLiveHandler = null;
            _wakeEvent.Set();
        }

        if (Thread.CurrentThread != _gpuThread && _gpuThread.IsAlive)
            _gpuThread.Join(TimeSpan.FromSeconds(10.0));

        if (!_gpuThread.IsAlive)
        {
            lock (_queueLock)
            {
                _wakeEvent.Dispose();
            }
        }
    }
}
