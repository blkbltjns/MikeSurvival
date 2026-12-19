#nullable enable
using System;
using System.Diagnostics;
using System.Globalization;
using System.IO;
using System.Threading;
using System.Threading.Tasks;
using Godot;
using MikeSurvival.GpuCompute;
using MikeSurvival.Model;

namespace MikeSurvival.Godot;

public partial class Main
{
    private void InitializeDynamicWaterAt(Meter px, Meter pz)
    {
        _streamer.FlushPendingDynamicWaterObstacles(_world.Terrain.DynamicWater);
        _world.Terrain.DynamicWater.UpdateFocus(px, pz);
        double wx = px.Meters().ToDisplayDouble();
        double wz = pz.Meters().ToDisplayDouble();
        _dynamicWaterRenderer.Sync(
            _world.Terrain.DynamicWater,
            _streamer.OriginXMeters,
            _streamer.OriginZMeters,
            wx,
            wz,
            _world.Terrain);
        _turbulenceParticles.UpdateParticles(
            _world.Terrain.DynamicWater,
            _streamer.OriginXMeters,
            _streamer.OriginZMeters,
            wx,
            SampleTerrainElevationNonSolvingMeters(wx, wz),
            wz,
            0.05f);
    }

    private void TickBackgroundStageBCoverage(Meter px, Meter pz)
    {
        if (_quitting || _world == null)
            return;

        TerrainField terrain = _world.Terrain;
        StageBCoverageManager stageB = terrain.StageBCoverage;
        if (stageB == null)
            return;

        int l0x = WorldGrid.WorldToCoord(WorldGridLevel.L0, px);
        int l0z = WorldGrid.WorldToCoord(WorldGridLevel.L0, pz);
        bool movedL0 = l0x != _lastStageBL0X || l0z != _lastStageBL0Z;

        if (movedL0)
        {
            _lastStageBL0X = l0x;
            _lastStageBL0Z = l0z;
            terrain.EnqueueStageAL9CoverageAround(px, pz);
            if (!SkipWatershed)
                terrain.EnqueueStageBNeighborhoodAround(px, pz);
        }
        if (!SkipWatershed)
            stageB.ThrowIfBackgroundFaulted();
    }

    private void DisposeStageBCompute()
    {
        try { _world?.Terrain?.StageBCoverage?.DrainAndCancelBackgroundQueue(); }
        catch (Exception ex) { GD.PrintErr($"[Main] DisposeStageBCompute cancel queue failed: {ex.Message}"); }
        try { _world?.Terrain?.StageBCoverage?.Dispose(); }
        catch (Exception ex) { GD.PrintErr($"[Main] DisposeStageBCompute StageBCoverage dispose failed: {ex.Message}"); }
        try { _world?.Terrain?.AttachStageBCompute(null); }
        catch (Exception ex) { GD.PrintErr($"[Main] DisposeStageBCompute detach failed: {ex.Message}"); }
        try { _gpuStageB?.Dispose(); }
        catch (Exception ex) { GD.PrintErr($"[Main] DisposeStageBCompute GpuStageB dispose failed: {ex.Message}"); }
        _gpuStageB = null;
    }

    private string GetSubBasinWatershedCachePath(
        UnifiedSubBasinId basinId,
        int seed,
        int targetDoy,
        double targetHourOfDay,
        RockiesWeatherOverride weatherOverride)
    {
        int quantizedMinuteOfDay = GpuWatershedCompute.QuantizeCacheHourMinutes(targetHourOfDay);
        string root = TryGetArgValue("--profile-cache-dir", out string dir)
            ? dir
            : ProjectSettings.GlobalizePath("res://.world_cache/basins");
        return Path.Combine(
            root,
            string.Create(
                CultureInfo.InvariantCulture,
                $"basin_{seed}_d{targetDoy}_h{quantizedMinuteOfDay:D4}_w{(int)weatherOverride}_{basinId.Value:X16}.bin"));
    }

    private static void ComputeWeatherEpoch(
        RockiesWeatherModel weather,
        out int epochDoy,
        out double epochHour,
        out double simSeconds)
    {
        WeatherClockState clock = weather.ReadClockState();
        simSeconds = clock.SimTimeSeconds.Seconds().ToDisplayDouble();
        epochDoy = Math.Clamp((int)Math.Floor(clock.EffectiveEpochDayOfYear.ToDisplayDouble()), 1, 365);
        epochHour = clock.EffectiveEpochHourOfDay.Hours().ToDisplayDouble();
    }

    private void ProfileRoutingMinute(UnifiedSubBasinId id, int n, int total, TimeSpan elapsed)
    {
        GD.Print($"[Routing] {id} minute {n}/{total} wall={elapsed.TotalMilliseconds:F1} ms yield={_gpuWatershed?.LastRoutingWait.TotalMilliseconds:F1} ms paced={_gpuWatershed?.LastPacedSubmissions}");
        if (n >= total || Stopwatch.GetTimestamp() >= Interlocked.Read(ref _profileRoutingResume))
            return;
        GD.Print("[Routing] profile gap started");
        while (!_quitting && Stopwatch.GetTimestamp() < Interlocked.Read(ref _profileRoutingResume))
            Thread.Sleep(10);
        GD.Print("[Routing] profile gap ended");
    }

    // Only the main thread changes the requested page during play. The worker
    // rechecks its immutable request before expensive work and at replay boundaries.
    private sealed record RoutingPage(long X, long Z)
    {
        public static RoutingPage At(Meter x, Meter z) =>
            new(WorldGrid.WorldToCoordLong(WorldGridLevel.L3, x),
                WorldGrid.WorldToCoordLong(WorldGridLevel.L3, z));
    }

    private bool InitializeGpuWatershedAt(Meter px, Meter pz)
    {
        if (_world == null || SkipWatershed) return false;
        _gpuWatershed ??= new GpuWatershedCompute(_watershedBudget);
        if (_args.ContainsKey("--profile-watershed"))
            _gpuWatershed.MinuteTiming = ProfileRoutingMinute;
        ComputeWeatherEpoch(_world.Weather, out int epochDay, out double epochHour, out double simSeconds);
        long minute = (long)Math.Floor(simSeconds / 60.0);
        bool bypass = _args.ContainsKey("--fresh-world") || _args.ContainsKey("--no-world-cache");
        _routingWeather = new WatershedRoutingHistory(_world.Terrain.Seed, epochDay, epochHour, _world.Weather.Override);
        var requestedPage = RoutingPage.At(px, pz);
        _requestedRoutingPage = requestedPage;
        if (!ActivateRoutingWatershed(_gpuWatershed, _world.Terrain, requestedPage, bypass, _routingWeather,
                reportPrewarm: _args.ContainsKey("--prewarm-cache"))
            || _activeSubBasin is null
            || !_routingWeather.ReplayTo(_gpuWatershed, _activeSubBasin.Id, minute, () => _quitting))
        {
            _requestedRoutingPage = null;
            _lastGpuClipOriginXMeters = _lastGpuClipOriginZMeters = double.NaN;
            return false;
        }
        Volatile.Write(ref _lastGpuCanonicalMinute, minute);
        _gpuWatershed.PublishResidentHydrology();
        _acceptedRoutingPage = requestedPage;
        _world.Terrain.AttachUnified2mHydrology(_gpuWatershed);
        GD.Print($"[Main] Unified 2m GPU watershed on {_gpuWatershed.DeviceName}, primary {_activeSubBasin.Id}, resident {_gpuWatershed.AllocatedVramBytes / (1024.0 * 1024.0):F1} MB");
        return true;
    }

    private bool ActivateRoutingWatershed(
        GpuWatershedCompute gpu,
        TerrainField terrain,
        RoutingPage page,
        bool bypass,
        WatershedRoutingHistory history,
        bool reportPrewarm = false)
    {
        bool Superseded() => _quitting || !ReferenceEquals(_requestedRoutingPage, page);
        if (Superseded()) return false;
        UnifiedWatershedPartitionResult partition = terrain.StageBCoverage.GetCanonicalSurvey(page.X, page.Z);
        if (Superseded()) return false;
        UnifiedSubBasinDescriptor survey = partition.WatershedAt(page.X, page.Z);
        UnifiedSubBasinDescriptor target = survey.ForPublicationIn(
            WorldGrid.ParentCoord(page.X, WorldGrid.LevelsL7ToL3),
            WorldGrid.ParentCoord(page.Z, WorldGrid.LevelsL7ToL3));
        if (Superseded()) return false;
        if (_activeSubBasin?.Id == target.Id && gpu.HasLoadedBasin) return true;

        gpu.PreparePrimarySwitch(target.Id);
        _activeSubBasin = null;
        if (Superseded()) return false;
        _loadingWatershedTotal = 1;
        _loadingWatershedDone = 0;
        int day = history.EpochDayOfYear;
        double hour = history.EpochHourOfDay;
        RockiesWeatherModel weather = history.EpochWeather;
        string path = GetSubBasinWatershedCachePath(target.Id, terrain.Seed, day, hour, weather.Override);
        using CacheWarmProgress? progress = reportPrewarm
            ? new CacheWarmProgress(gpu, [target], b =>
                gpu.HasRoutingState(b.Id) || (!bypass && GpuWatershedCompute.TryReadWatershedKey(
                    path, terrain.Seed, day, hour, weather.Override, out UnifiedSubBasinId key, out double seconds)
                    && key == b.Id && seconds == 0))
            : null;
        if (!gpu.TrySetPrimaryResidentSubBasin(target.Id))
        {
            if (Superseded()) return false;
            if (bypass || !gpu.TryLoadInitialWatershed(path, terrain.Seed, day, hour, weather.Override, target))
            {
                if (Superseded()) return false;
                progress?.BeginSimulation(target);
                bool runStage2 = _showcase == null || !_showcase.Stage1OnlyWatershed;
                gpu.LoadAndSpinUpWatershed(
                    () => UnifiedWatershedPartition.BuildRoutingGrid(terrain, survey),
                    weather, 274, day, hour, 0, runStage2: runStage2);
                if (runStage2 && !_args.ContainsKey("--no-world-cache"))
                    gpu.SaveToDiskCache(path, terrain.Seed, day, hour, weather.Override, 0, target.Id);
            }
            if (!gpu.TrySetPrimaryResidentSubBasin(target.Id))
                throw new InvalidOperationException($"Missing active watershed {target.Id} after initialization.");
        }
        _activeSubBasin = target;
        _loadingWatershedDone = 1;
        progress?.FinishBasin(target);
        return !Superseded();
    }

    private void UploadGpuClipmapIfNeeded(RoutingPage page)
    {
        if (_gpuWatershed == null || _streamer?.Assets == null)
            return;

        bool uploadedNew = ReferenceEquals(page, _acceptedRoutingPage)
            && _clipmapUploader.TryUploadLatest(_gpuWatershed);
        ImageTexture? liveTex = _clipmapUploader.Texture;
        Vector2 originWorldXZ = _clipmapUploader.OriginWorldXZ;
        float spanMeters = _clipmapUploader.SpanMeters;
        bool originShifted = double.IsNaN(_lastPushedStreamerOriginXMeters)
            || Math.Abs(_streamer.OriginXMeters - _lastPushedStreamerOriginXMeters) > 0.01
            || Math.Abs(_streamer.OriginZMeters - _lastPushedStreamerOriginZMeters) > 0.01;
        if ((uploadedNew || originShifted) && liveTex != null)
        {
            float relOriginX = (float)(originWorldXZ.X - _streamer.OriginXMeters);
            float relOriginZ = (float)(originWorldXZ.Y - _streamer.OriginZMeters);
            _streamer.Assets.SetTerrainSurfaceHydroClipmap(liveTex, relOriginX, relOriginZ, spanMeters, enabled: true);
            _lastPushedStreamerOriginXMeters = _streamer.OriginXMeters;
            _lastPushedStreamerOriginZMeters = _streamer.OriginZMeters;
        }
    }

    private void TickGpuWatershed(Meter px, Meter pz, bool simPaused)
    {
        if (SkipWatershed || _gpuWatershed == null || !_watershedReadyForRouting)
            return;

        _gpuWatershed.ThrowIfBackgroundFaulted();

        RoutingPage? page = _requestedRoutingPage;
        bool changedPage = page is null
            || page.X != WorldGrid.WorldToCoordLong(WorldGridLevel.L3, px)
            || page.Z != WorldGrid.WorldToCoordLong(WorldGridLevel.L3, pz);
        if (changedPage || page is null)
            _requestedRoutingPage = page = RoutingPage.At(px, pz);

        UploadGpuClipmapIfNeeded(page);

        double wx = px.Meters().ToDisplayDouble();
        double wz = pz.Meters().ToDisplayDouble();
        ComputeWeatherEpoch(_world.Weather, out int epochDoy, out double epochHour, out double simSeconds);
        long curMin = (long)Math.Floor(simSeconds / 60.0);
        long lastMin = Volatile.Read(ref _lastGpuCanonicalMinute);
        int deltaMin = (!simPaused && lastMin != long.MinValue && curMin > lastMin && (_showcase == null || !_showcase.Stage1OnlyWatershed))
            ? (int)Math.Min(curMin - lastMin, 60L)
            : 0;
        long startMinForTick = lastMin;
        if (deltaMin > 0)
            Volatile.Write(ref _lastGpuCanonicalMinute, lastMin + deltaMin);

        WatershedRoutingHistory routingWeather = _routingWeather
            ?? new WatershedRoutingHistory(_world.Terrain.Seed, epochDoy, epochHour, _world.Weather.Override);
        WatershedRoutingHistory history = _routingWeather = routingWeather.WithWeather(curMin, epochDoy, epochHour, _world.Weather.Override);
        bool movedClip = double.IsNaN(_lastGpuClipOriginXMeters)
            || Math.Abs(wx - _lastGpuClipOriginXMeters) >= 2.0
            || Math.Abs(wz - _lastGpuClipOriginZMeters) >= 2.0;
        bool needsResidentSync = changedPage || _activeSubBasin == null || !ReferenceEquals(_acceptedRoutingPage, page);
        float minuteFraction = (float)Math.Clamp((simSeconds - Math.Floor(simSeconds / 60.0) * 60.0) / 60.0, 0.0, 1.0);

        if (deltaMin <= 0 && !movedClip && !needsResidentSync)
            return;

        _lastGpuClipOriginXMeters = wx;
        _lastGpuClipOriginZMeters = wz;
        GpuWatershedCompute gpu = _gpuWatershed;
        bool bypassCache = _args.ContainsKey("--fresh-world") || _args.ContainsKey("--no-world-cache");
        bool publishHydrology = deltaMin > 0 || needsResidentSync;

        var liveReq = new GpuWatershedCompute.CoalescedLiveRequest
        {
            WorldX = wx,
            WorldZ = wz,
            InterpAlpha = 1f,
            DeltaMinutes = deltaMin,
            StartMinuteForTick = startMinForTick,
            SyncResidents = needsResidentSync,
            PublishHydrology = publishHydrology,
            DoClip = true,
            BypassCache = bypassCache,
            Terrain = _world.Terrain,
        };

        // Leave the last tenth of the interval for publication and jitter [D].
        long routingDeadline = _timeScale == 1.0 && !simPaused
            ? Stopwatch.GetTimestamp() + (long)((0.9 - minuteFraction) * 60.0 * Stopwatch.Frequency)
            : 0;
        gpu.PostCoalescedLiveRequest(in liveReq, req =>
        {
            bool Superseded() => _quitting || !ReferenceEquals(_requestedRoutingPage, page);
            if (Superseded() || req.Terrain == null) return;
            if (req.SyncResidents &&
                !ActivateRoutingWatershed(gpu, req.Terrain, page, req.BypassCache, history))
                return;
            UnifiedSubBasinDescriptor? activeBasin = _activeSubBasin;
            if (activeBasin is null) return;

            long end = req.StartMinuteForTick + req.DeltaMinutes;
            int tick = req.DeltaMinutes > 0 ? 1 : 0;
            long first = end - tick;
            if (!history.ReplayTo(gpu, activeBasin.Id, first, Superseded)) return;
            gpu.ExecuteAsyncLiveTickAndPack(
                req.WorldX, req.WorldZ, req.InterpAlpha, tick, history.At(first),
                WorldTimeSeconds.Seconds(first * 60.0),
                publishHydrology: req.PublishHydrology,
                repackClipmap: req.DoClip,
                routingDeadlineTimestampTicks: req.DeltaMinutes == 1 ? routingDeadline : 0);
            if (!Superseded())
                _acceptedRoutingPage = page;
        });
    }

    private void PushGpuWatershedClipmapToStreamer(double wx, double wz, float interpAlpha, bool force)
    {
        if (_gpuWatershed == null || !_gpuWatershed.HasLoadedBasin || _streamer?.Assets == null)
            return;

        bool movedClip = double.IsNaN(_lastGpuClipOriginXMeters)
            || Math.Abs(wx - _lastGpuClipOriginXMeters) >= 2.0
            || Math.Abs(wz - _lastGpuClipOriginZMeters) >= 2.0;
        if (!force && !movedClip)
            return;

        ImageTexture tex = _clipmapUploader.PackAndUpload(_gpuWatershed, wx, wz, interpAlpha, out Vector2 originWorldXZ, out float spanMeters);
        float relOriginX = (float)(originWorldXZ.X - _streamer.OriginXMeters);
        float relOriginZ = (float)(originWorldXZ.Y - _streamer.OriginZMeters);
        _streamer.Assets.SetTerrainSurfaceHydroClipmap(tex, relOriginX, relOriginZ, spanMeters, enabled: true);
        _lastGpuClipOriginXMeters = wx;
        _lastGpuClipOriginZMeters = wz;
        _lastPushedStreamerOriginXMeters = _streamer.OriginXMeters;
        _lastPushedStreamerOriginZMeters = _streamer.OriginZMeters;
    }

    private void ResetWaterProjectionState()
    {
        if (_pendingWaterProjection != null)
        {
            try
            {
                if (!_pendingWaterProjection.IsCompleted)
                    _pendingWaterProjection.Wait(TimeSpan.FromSeconds(2.0));
            }
            catch
            {
                // Ignore faulted/cancelled projection from prior calendar state.
            }
            if (_pendingWaterProjection.IsCompleted)
                _pendingWaterProjection = null;
        }
        _projectedWater = null;
        _projectionRoutingPage = null;
        _installedWaterRevision = 0;
    }

    private void UpdateWaterProjection(DynamicWaterField water, Meter x, Meter z)
    {
        ILiveWaterView? live = _gpuWatershed?.LiveWater;
        if (_pendingWaterProjection != null)
        {
            if (!_pendingWaterProjection.IsCompleted)
            {
                if (live == null)
                {
                    _projectedWater = null;
                    _projectionRoutingPage = null;
                    _installedWaterRevision = 0;
                }
                return;
            }

            Task<Action> projTask = _pendingWaterProjection;
            _pendingWaterProjection = null;
            Action? install = null;
            try
            {
                install = projTask.GetAwaiter().GetResult();
            }
            catch (Exception ex)
            {
                GD.PrintErr($"[Main] Water projection preparation failed: {ex.GetBaseException().Message}");
            }

            if (install != null
                && live != null
                && ReferenceEquals(_projectedWater, live)
                && ReferenceEquals(_projectionRoutingPage, _requestedRoutingPage))
            {
                install();
                _installedWaterRevision = live.PublicationRevision;
            }
            else
            {
                // Reset tracking on fault or stale page so the next frame retries cleanly.
                _projectedWater = null;
                _projectionRoutingPage = null;
            }
        }

        if (!ReferenceEquals(_acceptedRoutingPage, _requestedRoutingPage))
            return;

        if (live == null)
        {
            _projectedWater = null;
            _projectionRoutingPage = null;
            _installedWaterRevision = 0;
            water.UpdateFocus(x, z);
            return;
        }

        if (live == _projectedWater
            && _projectionStage == water.SurfaceStateRevision
            && (x - _projectionX).Abs() < WorldGrid.L0Meters
            && (z - _projectionZ).Abs() < WorldGrid.L0Meters)
        {
            return;
        }

        _projectedWater = live;
        _projectionX = x;
        _projectionZ = z;
        _projectionStage = water.SurfaceStateRevision;
        _projectionRoutingPage = _requestedRoutingPage;
        _pendingWaterProjection = Task.Run(() => water.PrepareFocus(x, z, live));
    }

    private bool DisposeGpuWatershed(bool canDisposeGpuWatershed = true)
    {
        bool waterProjClean = WaitForBackgroundTaskOnShutdown(ref _pendingWaterProjection, "WaterProjection", TimeSpan.FromSeconds(5.0));
        if (waterProjClean)
            _pendingWaterProjection = null;
        _projectedWater = null;
        _projectionRoutingPage = null;
        _watershedReadyForRouting = false;
        if (canDisposeGpuWatershed && waterProjClean)
        {
            if (_world != null)
                _world.Terrain.AttachUnified2mHydrology(null);
            if (_gpuWatershed != null)
            {
                _gpuWatershed.Dispose();
                _gpuWatershed = null;
            }
        }
        return waterProjClean;
    }
}
