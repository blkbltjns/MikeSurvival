using System;
using System.Collections.Generic;
using System.Diagnostics;
using System.Diagnostics.CodeAnalysis;
using System.Runtime.CompilerServices;
using System.Threading;
using System.Threading.Tasks;
using Godot;
using MikeSurvival.GpuCompute;
using MikeSurvival.Model;

namespace MikeSurvival.Godot;

public partial class TerrainStreamer3D
{
    private const byte EdgeWestBit = 1 << 0;
    private const byte EdgeEastBit = 1 << 1;
    private const byte EdgeNorthBit = 1 << 2;
    private const byte EdgeSouthBit = 1 << 3;

    /// <summary>
    /// Explicit per-edge and per-corner boundary transition flags for a 1 m or 2 m terrain cell,
    /// replacing bit-packed dual-meaning masks.
    /// </summary>
    internal readonly record struct CellBoundaryMask(
        byte CoarserNeighborEdges,
        byte UnrefinedNeighborEdges,
        byte CoarserOrUnrefinedCorners,
        byte Lod2OuterCorners)
    {
        public static readonly CellBoundaryMask None = default;
    }

    private readonly struct CellSnapshot
    {
        public readonly CellCoord Coord;
        public readonly int TargetLod;
        public readonly CellBoundaryMask BoundaryMask;
        public readonly int StateVersion;
        public readonly int CellFeatureRev;
        public readonly WorldFeature[] Features;
        public readonly BorderTreeSample[] BorderTrees;
        public readonly BorderObstacleSample[] BorderObstacles;
        public readonly bool HasDetailedTerrainData;

        public CellSnapshot(
            CellCoord coord,
            int targetLod,
            CellBoundaryMask boundaryMask,
            int stateVersion,
            int cellFeatureRev,
            WorldFeature[] features,
            BorderTreeSample[] borderTrees,
            BorderObstacleSample[] borderObstacles,
            bool hasDetailedTerrainData)
        {
            Coord = coord;
            TargetLod = targetLod;
            BoundaryMask = boundaryMask;
            StateVersion = stateVersion;
            CellFeatureRev = cellFeatureRev;
            Features = features;
            BorderTrees = borderTrees;
            BorderObstacles = borderObstacles;
            HasDetailedTerrainData = hasDetailedTerrainData;
        }
    }

    private void RemoveInFlightForCoord(CellCoord coord)
    {
        if (_inFlight.Count == 0)
            return;
        _inFlightRemoveScratch.Clear();
        foreach (var key in _inFlight)
        {
            if (key.Coord == coord)
                _inFlightRemoveScratch.Add(key);
        }
        foreach (var key in _inFlightRemoveScratch)
            _inFlight.Remove(key);
    }

    private static WorldFeature[] SnapshotFeatures(IReadOnlyList<WorldFeature> features)
    {
        int count = features.Count;
        if (count == 0)
            return Array.Empty<WorldFeature>();
        var arr = new WorldFeature[count];
        for (int i = 0; i < count; i++)
            arr[i] = features[i];
        return arr;
    }

    private static void EnsureStageBReadyProceduralCells(TerrainWorld world, IReadOnlyList<CellCoord> coords)
    {
        var stageBReady = new List<CellCoord>(coords.Count);
        StageBCoverageManager stageB = world.Terrain.StageBCoverage;
        for (int i = 0; i < coords.Count; i++)
        {
            CellCoord c = coords[i];
            if (IsStageBNeighborhoodReady(stageB, c.CellX, c.CellZ))
                stageBReady.Add(c);
        }
        if (stageBReady.Count > 0)
            world.Cells.EnsureProceduralBatch(world.Terrain, stageBReady);
    }

    /// <summary>
    /// Synchronously refreshes a single loaded L3 (54 m) cell whose cell-owned ecohydrology features
    /// were mutated live (for example, a thunderstorm lightning strike felling a tree).
    /// </summary>
    public bool RefreshLoadedCellImmediately(TerrainWorld? world, CellCoord coord)
    {
        if (world == null || !_loaded.TryGetValue(coord, out LoadedCell? existing))
            return false;

        _terrainRef = world.Terrain;
        int targetLod = existing.LodStepM;
        bool stageBReady = IsStageBNeighborhoodReady(world.Terrain.StageBCoverage, coord.CellX, coord.CellZ);
        CellBoundaryMask boundaryMask = ComputeBoundaryMask(coord, targetLod);

        int stateVersion = 0;
        int cellFeatureRev = 0;
        WorldFeature[] featuresSnapshot = Array.Empty<WorldFeature>();
        BorderTreeSample[] borderTrees = Array.Empty<BorderTreeSample>();
        BorderObstacleSample[] borderObstacles = Array.Empty<BorderObstacleSample>();

        if (stageBReady)
        {
            CellState state = world.Cells.GetOrCreateProcedural(world.Terrain, coord);
            world.Cells.SyncEcoFeaturesIfStale(world.Terrain, state);
            stateVersion = state.Version;
            cellFeatureRev = GetCellFeatureRevision(world.Terrain, coord);
            featuresSnapshot = SnapshotFeatures(state.Features);
            CollectBorderFeatures(world.Terrain, world.Cells, coord, targetLod, out borderTrees, out borderObstacles);
        }

        PreparedCell prepared = PrepareCellData(
            world.Terrain, coord, targetLod, boundaryMask, stateVersion, cellFeatureRev,
            featuresSnapshot, borderTrees, borderObstacles, useCoarseStartupFallback: !stageBReady);
        if (prepared.Failed)
            return false;

        // Purge any queued stale background build for this cell so the next tick never reverts the live edit.
        for (int i = _readyPending.Count - 1; i >= 0; i--)
        {
            if (_readyPending[i].Coord == coord)
                _readyPending.RemoveAt(i);
        }

        ApplyPreparedCell(prepared);
        return true;
    }

    public int RebuildLoadedCells(
        TerrainWorld world, Vector3 lookForward, double timeScale,
        int radiusCells = 2, bool includeFar = false)
    {
        _terrainRef = world.Terrain;
        (Meter px, Meter pz) = world.ProjectedPositionMeters;
        CellCoord center = CellCoord.FromWorld(px, pz);
        var toClear = new List<CellCoord>();
        foreach (CellCoord coord in _loaded.Keys)
        {
            if (radiusCells <= 0)
            {
                toClear.Add(coord);
            }
            else
            {
                int dx = Math.Abs(coord.CellX - center.CellX);
                int dz = Math.Abs(coord.CellZ - center.CellZ);
                if (dx <= radiusCells && dz <= radiusCells)
                    toClear.Add(coord);
            }
        }

        // Advance generation before tearing down cells or draining far-ring queues so any
        // in-flight worker from before the tuning/asset change is cleanly discarded.
        Interlocked.Increment(ref _rebuildGeneration);
        ClearBedTracking();

        foreach (CellCoord coord in toClear)
            UnloadLoadedCell(coord);
        _readyPending.Clear();
        _pendingDirtyBedCells.Clear();
        _pendingDirtyBedSet.Clear();
        while (_readyDirtyBedQueue.TryDequeue(out _))
            _dirtyBedTaskInFlight = false;
        while (_readyQueue.TryDequeue(out PreparedCell? drained))
            _inFlight.Remove((drained.Coord, drained.LodStepM, drained.InFlightFeatureVersion, drained.InFlightWaterStageRevision, drained.RebuildGeneration));

        if (includeFar)
        {
            _farRingInitialized = false;
            _farRingDirty = true;
            while (_readyFarRing.TryDequeue(out _))
                _farRingInFlight = false;
        }

        UpdateStreamingCore(
            world, lookForward, timeScale,
            immediateBootstrap: true,
            skipDiskCache: true,
            allowCacheSave: false);
        return toClear.Count;
    }

    private void UnloadLoadedCell(CellCoord coord)
    {
        _pendingDynObstacleOps.Add(new PendingDynamicObstacleOp(CellSourceTag(coord), null));
        LoadedCell cell = _loaded[coord];
        if (IsInstanceValid(cell.TerrainMesh))
            cell.TerrainMesh.Mesh = null;
        if (IsInstanceValid(cell.NativeTerrain))
            cell.NativeTerrain.Dispose();
        cell.NativeTerrain = null!;
        if (IsInstanceValid(cell.Root))
            cell.Root.QueueFree();
        _loaded.Remove(coord);
        RemoveInFlightForCoord(coord);
        RemoveCellBedHash(coord);
    }

    /// <summary>
    /// Streams cells around the survivor, prioritizes the look cone, prepares cells on
    /// background workers, and uploads completed meshes with a strict per-frame budget.
    /// </summary>
    public void UpdateStreaming(
        TerrainWorld world, Vector3 lookForward, double timeScale, bool immediateBootstrap = false)
        => UpdateStreamingCore(
            world, lookForward, timeScale,
            immediateBootstrap: immediateBootstrap,
            skipDiskCache: false,
            allowCacheSave: true);

    private void UpdateStreamingCore(
        TerrainWorld world,
        Vector3 lookForward,
        double timeScale,
        bool immediateBootstrap,
        bool skipDiskCache,
        bool allowCacheSave)
    {
        _terrainRef = world.Terrain;
        _pineRemnants.UpdateClock(world);
        (Meter px, Meter pz) = world.ProjectedPositionMeters;
        double playerX = px.Meters().ToDisplayDouble();
        double playerZ = pz.Meters().ToDisplayDouble();
        if (!immediateBootstrap && _hasPrevPlayerPos)
        {
            double mdx = playerX - _prevPlayerX;
            double mdz = playerZ - _prevPlayerZ;
            if (mdx * mdx + mdz * mdz > 1e-6)
                _lastMoveDir2 = new Vector2((float)mdx, (float)mdz).Normalized();
        }
        _prevPlayerX = playerX;
        _prevPlayerZ = playerZ;
        _hasPrevPlayerPos = true;
        RebaseOriginIfNeeded(playerX, playerZ);
        CellCoord center = CellCoord.FromWorld(px, pz);
        double cellSize = WorldCellStore.CellSizeMeters.Meters().ToDisplayDouble();

        List<CellCoord>? bootstrapCoords = immediateBootstrap
            ? new List<CellCoord>((_loadRadiusCells * 2 + 1) * (_loadRadiusCells * 2 + 1))
            : null;
        if (bootstrapCoords != null)
            CollectLoadRadiusCoords(center, bootstrapCoords);

        int currentWaterStageRev = world.Terrain.Unified2mHydrologyRevision;
        int currentWeatherResetRev = world.Weather.ResetRevision;
        bool weatherResetChanged = _lastWeatherResetRevision >= 0 && currentWeatherResetRev != _lastWeatherResetRevision;
        if (weatherResetChanged)
            _farRingDirty = true;
        _lastWeatherResetRevision = currentWeatherResetRev;

        float desiredFarHoleM = CurrentFarRingHoleRadiusM;
        if (_readyFarRing.TryDequeue(out PreparedFarRing? readyFar))
        {
            _farRingInFlight = false;
            if (readyFar.RebuildGeneration != Volatile.Read(ref _rebuildGeneration))
            {
                _farRingDirty = true;
            }
            else if (readyFar.Failed)
            {
                GD.PrintErr($"[TerrainStreamer3D] Far ring build failed: {readyFar.ErrorMessage}");
            }
            else
            {
                float builtHole = readyFar.HoleRadiusM > 0f ? readyFar.HoleRadiusM : desiredFarHoleM;
                double rdx = readyFar.OriginXMeters - OriginXMeters;
                double rdz = readyFar.OriginZMeters - OriginZMeters;
                if (MathF.Abs(builtHole - desiredFarHoleM) <= 1.0f
                    && (rdx * rdx + rdz * rdz) < FarRingRebuildDriftM * FarRingRebuildDriftM
                    && readyFar.WeatherResetRevision == currentWeatherResetRev)
                {
                    readyFar.HoleRadiusM = builtHole;
                    ApplyPreparedFarRing(readyFar);
                }
            }
        }

        double farDriftX = OriginXMeters - _farRingOriginX;
        double farDriftZ = OriginZMeters - _farRingOriginZ;
        bool farRingOutOfDate = !_farRingInitialized
            || _farRingDirty
            || !double.IsFinite(_farRingOriginX)
            || !double.IsFinite(_farRingOriginZ)
            || (farDriftX * farDriftX + farDriftZ * farDriftZ) >= FarRingRebuildDriftM * FarRingRebuildDriftM
            || MathF.Abs(_farRingBuiltHoleRadiusM - desiredFarHoleM) > 1.0f;
        if (farRingOutOfDate)
        {
            // Never stall the main thread with a synchronous PrepareFarRingData once the initial far ring exists.
            if (immediateBootstrap || !_farRingInitialized)
            {
                EnsureStartupCacheReady();
                WorldStartupCache.CacheKey cacheKey = BuildStartupCacheKey(world, center);
                PreparedFarRing farData;
                if (immediateBootstrap && !skipDiskCache && UseWorldStartupCache && !ForceFreshWorldStartup
                    && _startupCache.TryLoadFarRing(cacheKey, out PreparedFarRing? cachedFar))
                {
                    cachedFar.HoleRadiusM = desiredFarHoleM;
                    cachedFar.WeatherResetRevision = currentWeatherResetRev;
                    cachedFar.FromCache = true;
                    farData = cachedFar;
                }
                else
                {
                    farData = PrepareFarRingData(world.Terrain, OriginXMeters, OriginZMeters, desiredFarHoleM);
                    farData.WeatherResetRevision = currentWeatherResetRev;
                    if (immediateBootstrap && allowCacheSave && UseWorldStartupCache
                        && !farData.Failed && farData.HasCompleteStageBData)
                    {
                        WorldStartupCache cacheRef = _startupCache;
                        PreparedFarRing saveFar = farData;
                        _ = RunTrackedBackgroundTask(() => cacheRef.SaveFarRingAtomic(cacheKey, saveFar));
                    }
                }
                ApplyPreparedFarRing(farData);
                _farRingInitialized = true;
            }
            else if (!_farRingInFlight)
            {
                StartFarRingTask(
                    world.Terrain, OriginXMeters, OriginZMeters, desiredFarHoleM,
                    weatherResetRevision: currentWeatherResetRev);
            }
        }

        // 1. Unload distant cell meshes (committed state remains safe in WorldCellStore).
        _unloadScratch.Clear();
        float unloadSq = UnloadRadiusCells * UnloadRadiusCells;
        bool hasPendingFarOrigin = _farRingInitialized
            && double.IsFinite(_farRingOriginX)
            && double.IsFinite(_farRingOriginZ)
            && (Math.Abs(_farRingOriginX - OriginXMeters) > 0.01
                || Math.Abs(_farRingOriginZ - OriginZMeters) > 0.01);
        float activeHoleRadiusM = _farRingInitialized ? _farRingBuiltHoleRadiusM : desiredFarHoleM;
        double holeGuardSq = (activeHoleRadiusM + 12.0) * (activeHoleRadiusM + 12.0);
        foreach (CellCoord coord in _loaded.Keys)
        {
            float dx = coord.CellX - center.CellX;
            float dz = coord.CellZ - center.CellZ;
            double cxWorld = coord.CellX * cellSize;
            double czWorld = coord.CellZ * cellSize;
            double relCx = cxWorld - OriginXMeters;
            double relCz = czWorld - OriginZMeters;
            bool guardsFarRingHole = relCx * relCx + relCz * relCz < holeGuardSq;
            if (hasPendingFarOrigin)
            {
                double oldRelCx = cxWorld - _farRingOriginX;
                double oldRelCz = czWorld - _farRingOriginZ;
                if (oldRelCx * oldRelCx + oldRelCz * oldRelCz < holeGuardSq)
                    guardsFarRingHole = true;
            }
            if (dx * dx + dz * dz > unloadSq && !guardsFarRingHole)
                _unloadScratch.Add(coord);
        }
        foreach (CellCoord coord in _unloadScratch)
            UnloadLoadedCell(coord);

        if (immediateBootstrap && bootstrapCoords != null)
            EnsureStageBReadyProceduralCells(world, bootstrapCoords);

        float playerCellX = (float)(playerX / cellSize);
        float playerCellZ = (float)(playerZ / cellSize);
        CollectDesiredAndBuildCells(
            world, lookForward, timeScale,
            center, playerX, playerZ, cellSize, currentWaterStageRev, immediateBootstrap);

        if (immediateBootstrap)
        {
            EnsureStartupCacheReady();
            WorldStartupCache.CacheKey cacheKey = BuildStartupCacheKey(world, center);
            if (!skipDiskCache && UseWorldStartupCache && !ForceFreshWorldStartup
                && TryLoadValidatedCachedCells(cacheKey, world, center, cellSize, currentWaterStageRev, out List<PreparedCell>? cachedCells))
            {
                for (int i = 0; i < cachedCells.Count; i++)
                    ApplyPreparedCell(cachedCells[i]);
                LogBootstrapLod1Totals();
                return;
            }

            int buildCount = _buildScratch.Count;
            CellSnapshot[] snapshots = BuildCellSnapshots(world.Terrain, world.Cells, buildCount);

            var preparedAll = new PreparedCell[buildCount];
            TerrainField bootstrapTerrain = world.Terrain;
            Parallel.For(0, buildCount, i =>
            {
                CellSnapshot s = snapshots[i];
                preparedAll[i] = PrepareCellData(
                    bootstrapTerrain, s.Coord, s.TargetLod, s.BoundaryMask,
                    s.StateVersion, s.CellFeatureRev, s.Features, s.BorderTrees, s.BorderObstacles,
                    useCoarseStartupFallback: !s.HasDetailedTerrainData);
            });

            for (int i = 0; i < buildCount; i++)
                ApplyPreparedCell(preparedAll[i]);

            if (allowCacheSave && UseWorldStartupCache && buildCount > 0 && bootstrapTerrain.Unified2mHydrology == null)
            {
                WorldStartupCache cacheRef = _startupCache;
                WorldStartupCache.AssetRegistry regRef = _cacheRegistry;
                PreparedCell[] saveArr = preparedAll;
                _ = RunTrackedBackgroundTask(() => cacheRef.SaveCellsAtomic(cacheKey, regRef, saveArr));
            }

            LogBootstrapLod1Totals();
            return;
        }

        // 3. Drain ready builds, prioritizing near LOD1 upgrades ahead of distant or feature/stage refreshes.
        int currentRebuildGen = Volatile.Read(ref _rebuildGeneration);
        while (_readyQueue.TryDequeue(out PreparedCell? dequeued))
        {
            _inFlight.Remove((dequeued.Coord, dequeued.LodStepM, dequeued.InFlightFeatureVersion, dequeued.InFlightWaterStageRevision, dequeued.RebuildGeneration));
            if (dequeued.RebuildGeneration != currentRebuildGen)
                continue;
            if (dequeued.Failed)
            {
                GD.PrintErr($"[TerrainStreamer3D] Background cell ({dequeued.Coord.CellX},{dequeued.Coord.CellZ}) failed: {dequeued.ErrorMessage}");
                continue;
            }
            _readyPending.Add(dequeued);
        }

        for (int i = _readyPending.Count - 1; i >= 0; i--)
        {
            PreparedCell cand = _readyPending[i];
            bool isPartial = cand.RebuildKind != CellRebuildKind.Full;
            bool isWaterOnly = cand.RebuildKind == CellRebuildKind.WaterOnly;
            bool isTerrainOnly = cand.RebuildKind == CellRebuildKind.TerrainOnly;
            int candLocalStageRev = world.Terrain.Unified2mHydrologyRevision;
            if (!_desiredCells.TryGetValue(cand.Coord, out var desired)
                || !ReferenceEquals(cand.FeatureWaterSource, world.Terrain.Unified2mHydrology)
                || desired.TargetLod != cand.LodStepM
                || (!isWaterOnly && GridStepMeters(cand.GridHeights) != desired.GridStep)
                || (!isPartial && desired.Version > 0 && desired.Version != cand.FeatureVersion)
                || (!isPartial && desired.CellFeatureRev > 0 && desired.CellFeatureRev != cand.CellFeatureRevision)
                || (cand.HasDetailedTerrainData && (cand.WaterStageRevision != candLocalStageRev
                    || (isPartial && cand.InFlightWaterStageRevision != candLocalStageRev)))
                || cand.BedRevision != GetCellBedRevision(world.Terrain, cand.Coord, cellSize)
                || (!isWaterOnly && cand.BoundaryMask != ComputeBoundaryMask(cand.Coord, cand.LodStepM)))
            {
                _readyPending.RemoveAt(i);
                continue;
            }
            if (_loaded.TryGetValue(cand.Coord, out LoadedCell? cur)
                && ((cur.HasDetailedTerrainData && !cand.HasDetailedTerrainData)
                    || (isPartial && !ReferenceEquals(cur.FeatureWaterSource, cand.FeatureWaterSource))
                    || (cur.LodStepM == cand.LodStepM
                        && ReferenceEquals(cur.FeatureWaterSource, cand.FeatureWaterSource)
                        && (isWaterOnly || GridStepMeters(cur.GridHeights) == GridStepMeters(cand.GridHeights))
                        && cur.BoundaryMask == cand.BoundaryMask
                        && cur.HasDetailedTerrainData == cand.HasDetailedTerrainData
                        && (isPartial || (cur.FeatureVersion == cand.FeatureVersion && cur.CellFeatureRevision == cand.CellFeatureRevision))
                        && (isTerrainOnly || cur.WaterStageRevision == cand.WaterStageRevision))))
            {
                _readyPending.RemoveAt(i);
            }
        }

        float ReadyUploadScore(PreparedCell p)
        {
            ComputeCellApproachMetrics(
                p.Coord, playerX, playerZ, playerCellX, playerCellZ, cellSize,
                out _, out _, out float pDist, out float pBorderM);
            _loaded.TryGetValue(p.Coord, out LoadedCell? cur);
            bool upgrade = cur == null || cur.LodStepM > p.LodStepM;
            bool isNear = pDist <= 1.82f || pBorderM <= 74.0f;
            bool nearLod1Upgrade = upgrade && p.LodStepM == 1 && isNear;
            float bonus = nearLod1Upgrade ? -25.0f
                : (upgrade && isNear) ? -15.0f
                : upgrade ? -5.0f
                : 6.0f;
            return pDist + bonus;
        }

        if (_readyPending.Count > 1)
            _readyPending.Sort((a, b) => ReadyUploadScore(a).CompareTo(ReadyUploadScore(b)));

        int uploads = 0;
        while (_readyPending.Count > 0)
        {
            PreparedCell ready = _readyPending[0];
            ComputeCellApproachMetrics(
                ready.Coord, playerX, playerZ, playerCellX, playerCellZ, cellSize,
                out _, out _, out float pDist, out float pBorderM);
            _loaded.TryGetValue(ready.Coord, out LoadedCell? cur);
            bool isNearLod1Upgrade = (cur == null || cur.LodStepM > ready.LodStepM)
                && ready.LodStepM == 1
                && (pDist <= 1.82f || pBorderM <= 74.0f);
            bool isFastUpload = isNearLod1Upgrade;
            bool isTiny = ready.LodStepM >= 6;

            if (uploads >= MaxUploadsPerFrame && !isTiny && !isFastUpload)
                break;
            if (uploads >= 2)
                break;

            _readyPending.RemoveAt(0);
            ApplyPreparedCell(ready);
            uploads++;
            if (!isTiny && !isFastUpload)
                break;
        }

        // A developer capture waits for all previously dispatched work to finish.
        if (DrainVisualWork) return;

        // 4. Dispatch highest-priority builds: reserve 3 of 4 worker slots for near LOD1 upgrades
        //    and cap concurrent LOD6 builds so distant terrain never starves near cells.
        bool anyNearLod1Queued = false;
        for (int i = 0; i < _buildScratch.Count; i++)
        {
            var b = _buildScratch[i];
            if (b.IsNearLodUpgrade && b.TargetLod == 1)
            {
                bool alreadyInFlight = _inFlight.Contains((b.Coord, b.TargetLod, b.Version, currentWaterStageRev, currentRebuildGen))
                    || (b.Version == 1 && _inFlight.Contains((b.Coord, b.TargetLod, 0, currentWaterStageRev, currentRebuildGen)));
                if (!alreadyInFlight)
                {
                    anyNearLod1Queued = true;
                    break;
                }
            }
        }

        int inFlightLod6 = 0;
        int inFlightUnloadedNonLod1 = 0;
        foreach (var k in _inFlight)
        {
            if (k.Lod >= 6) inFlightLod6++;
            if (k.Lod > 1 && !_loaded.ContainsKey(k.Coord)) inFlightUnloadedNonLod1++;
        }

        foreach (var (coord, targetLod, stateVersion, cellFeatureRev, _, isNearLodUpgrade, rebuildKind, stageBReady) in _buildScratch)
        {
            int inFlightNow = Volatile.Read(ref _inFlightCount);
            if (inFlightNow >= MaxConcurrentBackgroundBuilds)
                break;
            bool isNearLod1Upgrade = isNearLodUpgrade && targetLod == 1;
            bool isUnloadedCell = !_loaded.ContainsKey(coord);
            bool allowUnloadedHorizonSlot = isUnloadedCell && !isNearLod1Upgrade && inFlightUnloadedNonLod1 < 2;
            if (anyNearLod1Queued && !isNearLod1Upgrade && !allowUnloadedHorizonSlot && inFlightNow >= 1)
                continue;
            if (!isNearLodUpgrade && !allowUnloadedHorizonSlot && inFlightNow >= MaxConcurrentBackgroundBuilds - 1)
                continue;
            int maxLod6 = isUnloadedCell ? 2 : 1;
            if (targetLod >= 6 && inFlightLod6 >= maxLod6)
                continue;

            int launchedWaterStageRev = currentWaterStageRev;
            int launchedRebuildGen = Volatile.Read(ref _rebuildGeneration);
            var key = (coord, targetLod, stateVersion, launchedWaterStageRev, launchedRebuildGen);
            if (_inFlight.Contains(key)
                || (stateVersion == 1 && _inFlight.Contains((coord, targetLod, 0, launchedWaterStageRev, launchedRebuildGen))))
                continue;

            _loaded.TryGetValue(coord, out LoadedCell? loadedCell);
            bool canWaterOnly = rebuildKind == CellRebuildKind.WaterOnly
                && loadedCell != null
                && loadedCell.LodStepM == targetLod
                && loadedCell.GridHeights != null;
            bool canTerrainOnly = rebuildKind == CellRebuildKind.TerrainOnly
                && loadedCell != null
                && loadedCell.LodStepM == targetLod;
            float[]? waterOnlyHeights = null;
            ShoreSupportData previousSupport = ShoreSupportData.Empty;
            if (loadedCell != null && (canWaterOnly || canTerrainOnly))
            {
                waterOnlyHeights = loadedCell.GridHeights;
                previousSupport = loadedCell.ShoreSupport;
            }
            int partialBedRev = (canWaterOnly || canTerrainOnly) ? GetCellBedRevision(world.Terrain, coord, cellSize) : 0;

            world.Cells.TryGet(coord, out CellState? existingState);
            bool hasExistingState = existingState != null;
            CellBoundaryMask boundaryMask = ComputeBoundaryMask(coord, targetLod);
            _inFlight.Add(key);
            Interlocked.Increment(ref _inFlightCount);
            if (targetLod >= 6) inFlightLod6++;
            if (isUnloadedCell && targetLod > 1) inFlightUnloadedNonLod1++;

            TerrainField terrain = world.Terrain;
            WorldCellStore cellStore = world.Cells;
            IUnified2mHydrologySource? launchedSource = terrain.Unified2mHydrology;
            bool needBgCellCreate = stageBReady && !hasExistingState;
            bool useCoarseStartupFallback = !stageBReady;

            _ = RunTrackedBackgroundTask(() =>
            {
                try
                {
                    if (_disposed)
                        return;
                    PreparedCell prepared;
                    ShoreSupportData nextSupport = (canWaterOnly || canTerrainOnly) && waterOnlyHeights != null
                        ? ReadShoreSupport(terrain, coord, targetLod, GridStepMeters(waterOnlyHeights), stageBReady)
                        : previousSupport;
                    bool movedBank = canWaterOnly && !previousSupport.ContentEquals(nextSupport);
                    // A snow contour alone cannot move a feature. Changes to the refined
                    // bed or its stitched edges require new prop anchor heights.
                    bool refitAnchors = (canTerrainOnly && (!previousSupport.IsEmpty || !nextSupport.IsEmpty))
                        || (movedBank && !previousSupport.HasSameFootprint(nextSupport));

                    if (canWaterOnly && !movedBank && waterOnlyHeights != null)
                    {
                        prepared = PrepareCellWaterOnlyData(
                            terrain, coord, targetLod, boundaryMask, stateVersion, cellFeatureRev,
                            partialBedRev, waterOnlyHeights, useCoarseStartupFallback);
                        prepared.InFlightFeatureVersion = stateVersion;
                        prepared.InFlightWaterStageRevision = launchedWaterStageRev;
                    }
                    else if (!refitAnchors && (canTerrainOnly || movedBank))
                    {
                        WorldFeature[] workerFeatures = !useCoarseStartupFallback && targetLod <= 2 && existingState != null
                            ? SnapshotFeatures(existingState.Features)
                            : Array.Empty<WorldFeature>();
                        BorderTreeSample[] workerBorderTrees = Array.Empty<BorderTreeSample>();
                        BorderObstacleSample[] workerBorderObstacles = Array.Empty<BorderObstacleSample>();
                        if (!useCoarseStartupFallback)
                            CollectBorderFeatures(terrain, cellStore, coord, targetLod, out workerBorderTrees, out workerBorderObstacles);

                        prepared = PrepareCellTerrainOnlyData(
                            terrain, coord, targetLod, boundaryMask, stateVersion, cellFeatureRev, partialBedRev,
                            workerFeatures, workerBorderTrees, workerBorderObstacles,
                            useCoarseStartupFallback, includeWaterMesh: movedBank);
                        if (movedBank) prepared.RebuildKind = CellRebuildKind.WaterAndTerrain;
                        prepared.InFlightFeatureVersion = stateVersion;
                        prepared.InFlightWaterStageRevision = launchedWaterStageRev;
                    }
                    else
                    {
                        WorldFeature[] workerFeatures = Array.Empty<WorldFeature>();
                        int workerStateVersion = stateVersion;
                        int workerCellFeatureRev = cellFeatureRev;
                        BorderTreeSample[] workerBorderTrees = Array.Empty<BorderTreeSample>();
                        BorderObstacleSample[] workerBorderObstacles = Array.Empty<BorderObstacleSample>();
                        if (!useCoarseStartupFallback)
                        {
                            if (needBgCellCreate)
                            {
                                CellState created = cellStore.GetOrCreateProcedural(terrain, coord);
                                workerStateVersion = created.Version;
                                workerFeatures = SnapshotFeatures(created.Features);
                                workerCellFeatureRev = GetCellFeatureRevision(terrain, coord);
                            }
                            else if (existingState != null)
                            {
                                cellStore.SyncEcoFeaturesIfStale(terrain, existingState);
                                workerStateVersion = existingState.Version;
                                workerFeatures = SnapshotFeatures(existingState.Features);
                                workerCellFeatureRev = GetCellFeatureRevision(terrain, coord);
                            }
                            CollectBorderFeatures(terrain, cellStore, coord, targetLod, out workerBorderTrees, out workerBorderObstacles);
                        }
                        prepared = PrepareCellData(
                            terrain, coord, targetLod, boundaryMask, workerStateVersion, workerCellFeatureRev,
                            workerFeatures, workerBorderTrees, workerBorderObstacles, useCoarseStartupFallback);
                        prepared.InFlightFeatureVersion = stateVersion;
                        prepared.InFlightWaterStageRevision = launchedWaterStageRev;
                    }

                    // Tag the request, even when its partial worker starts after an attachment.
                    prepared.FeatureWaterSource = launchedSource;
                    prepared.RebuildGeneration = launchedRebuildGen;
                    if (!_disposed)
                        _readyQueue.Enqueue(prepared);
                }
                catch (Exception ex)
                {
                    if (!_disposed)
                    {
                        _readyQueue.Enqueue(new PreparedCell
                        {
                            Coord = coord,
                            LodStepM = targetLod,
                            FeatureVersion = stateVersion,
                            InFlightFeatureVersion = stateVersion,
                            CellFeatureRevision = cellFeatureRev,
                            InFlightWaterStageRevision = launchedWaterStageRev,
                            RebuildGeneration = launchedRebuildGen,
                            Failed = true,
                            ErrorMessage = ex.Message,
                        });
                    }
                }
                finally
                {
                    Interlocked.Decrement(ref _inFlightCount);
                }
            });
        }
    }

    [MemberNotNull(nameof(_startupCache), nameof(_cacheRegistry))]
    private void EnsureStartupCacheReady()
    {
        if (_startupCache == null)
            _startupCache = new WorldStartupCache(WorldStartupCache.DefaultCacheDir());
        if (_cacheRegistry == null)
            _cacheRegistry = new WorldStartupCache.AssetRegistry(_assets, _trackMesh, _trackMat, _pineRemnants);
    }

    private WorldStartupCache.CacheKey BuildStartupCacheKey(TerrainWorld world, CellCoord center)
        => new WorldStartupCache.CacheKey(
            world.Terrain.Seed,
            center.CellX,
            center.CellZ,
            _loadRadiusCells,
            WorldGrid.L3Meters.Meters().ToDisplayDouble(),
            OriginXMeters,
            OriginZMeters,
            world.Weather.DayOfYear.ToDisplayDouble(),
            world.Weather.HourOfDay.Hours().ToDisplayDouble(),
            world.Weather.Override);

    [MethodImpl(MethodImplOptions.AggressiveInlining)]
    private static int GetCellFeatureRevision(TerrainField terrain, CellCoord coord)
        => terrain.HasEcohydrologyCell(coord.CellX, coord.CellZ)
            ? terrain.GetCellFeatures(coord.CellX, coord.CellZ, materializeIfCompacted: false).CellFeatureRevision
            : 0;

    private bool TryLoadValidatedCachedCells(
        in WorldStartupCache.CacheKey cacheKey,
        TerrainWorld world,
        CellCoord center,
        double cellSize,
        int currentWaterStageRev,
        [NotNullWhen(true)] out List<PreparedCell>? orderedCells)
    {
        orderedCells = null;
        if (world.Terrain.Unified2mHydrology != null
            || _startupCache == null
            || _cacheRegistry == null
            || !_startupCache.TryLoadCells(cacheKey, _cacheRegistry, out List<PreparedCell>? rawCells))
        {
            return false;
        }

        var byCoord = new Dictionary<CellCoord, PreparedCell>(rawCells.Count);
        for (int i = 0; i < rawCells.Count; i++)
            byCoord[rawCells[i].Coord] = rawCells[i];

        if (_buildScratch.Count == 0 || byCoord.Count < _buildScratch.Count)
            return false;

        var matched = new List<PreparedCell>(_buildScratch.Count);
        for (int i = 0; i < _buildScratch.Count; i++)
        {
            var req = _buildScratch[i];
            CellBoundaryMask expectedMask = ComputeBoundaryMask(req.Coord, req.TargetLod);
            int expectedSide = CellSpanM / _desiredCells[req.Coord].GridStep + 1;
            // Unified2mHydrology is null on this path, so expected shoreline support is always empty.
            if (!byCoord.TryGetValue(req.Coord, out PreparedCell? cached)
                || cached.LodStepM != req.TargetLod
                || cached.GridHeights.Length != expectedSide * expectedSide
                || cached.BoundaryMask != expectedMask
                || cached.HasDetailedTerrainData != req.HasDetailedTerrainData
                || cached.FeatureVersion != req.Version
                || cached.CellFeatureRevision != req.CellFeatureRev
                || cached.BedRevision != GetCellBedRevision(world.Terrain, req.Coord, cellSize)
                || cached.WaterStageRevision != currentWaterStageRev
                || !cached.ShoreSupport.IsEmpty)
            {
                return false;
            }
            matched.Add(cached);
        }

        // Water geometry belongs to the current publication, even on a terrain cache hit.
        Parallel.ForEach(matched, cell => PopulateCellWater(world.Terrain, cell, cell.GridHeights));
        orderedCells = matched;
        return true;
    }

    public void Stage1InitializeBasinCells(TerrainWorld world)
    {
        _terrainRef = world.Terrain;
        (Meter px, Meter pz) = world.ProjectedPositionMeters;
        double playerX = px.Meters().ToDisplayDouble();
        double playerZ = pz.Meters().ToDisplayDouble();
        RebaseOriginIfNeeded(playerX, playerZ);
        CellCoord center = CellCoord.FromWorld(px, pz);
        EnsureStartupCacheReady();
        _stagedCacheKey = BuildStartupCacheKey(world, center);
        _lastWeatherResetRevision = world.Weather.ResetRevision;

        CollectLoadRadiusCoords(center, _stagedBootstrapCoords);
    }

    public void Stage2StartFarRingAsync(TerrainField terrain, out bool fromCache, int weatherResetRevision = 0)
    {
        while (_readyFarRing.TryDequeue(out _)) { }
        EnsureStartupCacheReady();
        WorldStartupCache.CacheKey cacheKey = _stagedCacheKey;
        bool tryCache = UseWorldStartupCache && !ForceFreshWorldStartup && _startupCache.HasMatchingFarRingHeader(cacheKey);
        fromCache = tryCache;

        int rev = weatherResetRevision != 0 ? weatherResetRevision : Math.Max(0, _lastWeatherResetRevision);
        StartFarRingTask(
            terrain, OriginXMeters, OriginZMeters, CurrentFarRingHoleRadiusM,
            tryCache: tryCache, cacheRef: _startupCache, cacheKey: cacheKey,
            allowSave: UseWorldStartupCache, weatherResetRevision: rev);
    }

    private void CollectLoadRadiusCoords(CellCoord center, List<CellCoord> output)
    {
        output.Clear();
        int loadR = _loadRadiusCells;
        float loadMaxD = LoadMaxDistCells;
        for (int dz = -loadR; dz <= loadR; dz++)
        {
            for (int dx = -loadR; dx <= loadR; dx++)
            {
                if (MathF.Sqrt(dx * dx + dz * dz) > loadMaxD)
                    continue;
                output.Add(new CellCoord(center.CellX + dx, center.CellZ + dz));
            }
        }
    }

    [MethodImpl(MethodImplOptions.AggressiveInlining)]
    private static void ComputeCellApproachMetrics(
        CellCoord coord,
        double playerX,
        double playerZ,
        float playerCellX,
        float playerCellZ,
        double cellSize,
        out float cdx,
        out float cdz,
        out float contDist,
        out float borderDistM)
    {
        cdx = coord.CellX - playerCellX;
        cdz = coord.CellZ - playerCellZ;
        contDist = MathF.Sqrt(cdx * cdx + cdz * cdz);
        double halfCell = cellSize * 0.5;
        double cellMinX = coord.CellX * cellSize - halfCell;
        double cellMaxX = cellMinX + cellSize;
        double cellMinZ = coord.CellZ * cellSize - halfCell;
        double cellMaxZ = cellMinZ + cellSize;
        double borderDx = playerX < cellMinX ? (cellMinX - playerX) : (playerX > cellMaxX ? (playerX - cellMaxX) : 0.0);
        double borderDz = playerZ < cellMinZ ? (cellMinZ - playerZ) : (playerZ > cellMaxZ ? (playerZ - cellMaxZ) : 0.0);
        borderDistM = (float)Math.Sqrt(borderDx * borderDx + borderDz * borderDz);
    }

    public void Stage3StartCells(
        TerrainWorld world, Vector3 lookForward, double timeScale, out int totalCells, out bool fromCache)
    {
        _terrainRef = world.Terrain;
        (Meter px, Meter pz) = world.ProjectedPositionMeters;
        double playerX = px.Meters().ToDisplayDouble();
        double playerZ = pz.Meters().ToDisplayDouble();
        CellCoord center = CellCoord.FromWorld(px, pz);
        double cellSize = WorldCellStore.CellSizeMeters.Meters().ToDisplayDouble();
        int currentWaterStageRev = world.Terrain.Unified2mHydrologyRevision;
        EnsureStartupCacheReady();
        _stagedCacheKey = BuildStartupCacheKey(world, center);
        _lastWeatherResetRevision = world.Weather.ResetRevision;

        EnsureStageBReadyProceduralCells(world, _stagedBootstrapCoords);
        CollectDesiredAndBuildCells(
            world, lookForward, timeScale,
            center, playerX, playerZ, cellSize, currentWaterStageRev, immediateBootstrap: true);

        int buildCount = _buildScratch.Count;
        totalCells = buildCount;
        _stagedTotalCount = buildCount;
        _stagedUploadedCount = 0;
        _stagedNextIndex = 0;
        _stagedFreshCellsForCache.Clear();
        while (_stagedReadyQueue.TryDequeue(out _)) { }

        if (buildCount <= 0)
        {
            _stagedCellsFromCache = false;
            fromCache = false;
            return;
        }

        if (UseWorldStartupCache && !ForceFreshWorldStartup
            && TryLoadValidatedCachedCells(_stagedCacheKey, world, center, cellSize, currentWaterStageRev, out List<PreparedCell>? cachedCells))
        {
            _stagedCellsFromCache = true;
            fromCache = true;
            for (int i = 0; i < cachedCells.Count; i++)
                _stagedReadyQueue.Enqueue(cachedCells[i]);
            GD.Print($"[TerrainStreamer3D] Loaded {cachedCells.Count} startup cells from recent-world cache.");
            return;
        }

        _stagedCellsFromCache = false;
        fromCache = false;
        CellSnapshot[] snapshots = BuildCellSnapshots(world.Terrain, world.Cells, buildCount);

        TerrainField terrain = world.Terrain;
        int workerCount = Math.Clamp(System.Environment.ProcessorCount, 1, buildCount);
        for (int w = 0; w < workerCount; w++)
        {
            _ = RunTrackedBackgroundTask(() =>
            {
                while (!_disposed)
                {
                    int idx = Interlocked.Increment(ref _stagedNextIndex) - 1;
                    if (idx >= buildCount)
                        break;

                    CellSnapshot s = snapshots[idx];
                    try
                    {
                        PreparedCell prepared = PrepareCellData(
                            terrain, s.Coord, s.TargetLod, s.BoundaryMask,
                            s.StateVersion, s.CellFeatureRev, s.Features, s.BorderTrees, s.BorderObstacles,
                            useCoarseStartupFallback: !s.HasDetailedTerrainData);
                        if (!_disposed)
                            _stagedReadyQueue.Enqueue(prepared);
                    }
                    catch (Exception ex)
                    {
                        if (!_disposed)
                        {
                            _stagedReadyQueue.Enqueue(new PreparedCell
                            {
                                Coord = s.Coord,
                                LodStepM = s.TargetLod,
                                FeatureVersion = s.StateVersion,
                                CellFeatureRevision = s.CellFeatureRev,
                                Failed = true,
                                ErrorMessage = ex.Message,
                            });
                        }
                    }
                }
            });
        }
    }

    public bool Stage3StepCells(TerrainWorld world, out int uploadedCount, out int totalCount)
    {
        int maxPerFrame = _stagedCellsFromCache ? 16 : 6;
        double budgetMs = _stagedCellsFromCache ? 40.0 : 25.0;
        int uploads = 0;
        long uploadStartTicks = Stopwatch.GetTimestamp();
        while (uploads < maxPerFrame && _stagedReadyQueue.TryDequeue(out PreparedCell? ready))
        {
            if (ready.Failed)
            {
                GD.PrintErr($"[TerrainStreamer3D] Staged cell ({ready.Coord.CellX},{ready.Coord.CellZ}) failed: {ready.ErrorMessage}");
            }
            else
            {
                ApplyPreparedCell(ready);
                if (UseWorldStartupCache && !_stagedCellsFromCache)
                    _stagedFreshCellsForCache.Add(ready);
            }

            _stagedUploadedCount++;
            uploads++;
            if (uploads >= 4 && Stopwatch.GetElapsedTime(uploadStartTicks).TotalMilliseconds > budgetMs)
                break;
        }

        uploadedCount = _stagedUploadedCount;
        totalCount = _stagedTotalCount;
        if (_stagedUploadedCount < _stagedTotalCount)
            return false;

        if (UseWorldStartupCache && world.Terrain.Unified2mHydrology == null
            && !_stagedCellsFromCache && _stagedFreshCellsForCache.Count == _stagedTotalCount && _stagedTotalCount > 0
            && _startupCache != null && _cacheRegistry != null)
        {
            WorldStartupCache cacheRef = _startupCache;
            WorldStartupCache.AssetRegistry regRef = _cacheRegistry;
            WorldStartupCache.CacheKey cacheKey = _stagedCacheKey;
            var saveSnapshot = new List<PreparedCell>(_stagedFreshCellsForCache);
            _ = RunTrackedBackgroundTask(() => cacheRef.SaveCellsAtomic(cacheKey, regRef, saveSnapshot));
        }
        _stagedFreshCellsForCache.Clear();

        _stagedBootstrapCoords.Clear();
        LogBootstrapLod1Totals();
        return true;
    }

    private static bool IsStageBNeighborhoodReady(StageBCoverageManager stageB, int cellX, int cellZ)
    {
        for (int dz = -1; dz <= 1; dz++)
        {
            for (int dx = -1; dx <= 1; dx++)
            {
                if (!stageB.TryGetL3Container(cellX + dx, cellZ + dz, out _))
                    return false;
            }
        }
        return true;
    }

    private void CollectDesiredAndBuildCells(
        TerrainWorld world, Vector3 lookForward, double timeScale,
        CellCoord center, double playerX, double playerZ, double cellSize,
        int currentWaterStageRev, bool immediateBootstrap = false)
    {
        _desiredCells.Clear();
        _buildScratch.Clear();
        Vector2 fwd2 = new Vector2(lookForward.X, lookForward.Z);
        if (fwd2.LengthSquared() > 1e-4f) fwd2 = fwd2.Normalized();
        bool isMoving = world.IsMoving && world.CreditedSpeedMps > SpeedMps.Zero;
        Vector2 moveDir2 = _lastMoveDir2.LengthSquared() > 0.1f ? _lastMoveDir2 : fwd2;
        float effSpeedMps = isMoving
            ? (float)(world.CreditedSpeedMps.Mps().ToDisplayDouble() * Math.Max(1.0, timeScale))
            : 0f;
        float speedBoost01 = isMoving ? Math.Clamp(effSpeedMps / 4.5f, 0.35f, 1.0f) : 0f;
        float playerCellX = (float)(playerX / cellSize);
        float playerCellZ = (float)(playerZ / cellSize);

        int loadR = _loadRadiusCells;
        float loadMaxD = LoadMaxDistCells;
        float lod2RadiusCells = float.IsPositiveInfinity(RealTreesLodMeters)
            ? 5.5f
            : Math.Clamp((RealTreesLodMeters * 0.55f) / CellSpanF, 2.25f, 5.5f);

        for (int dz = -loadR; dz <= loadR; dz++)
        {
            for (int dx = -loadR; dx <= loadR; dx++)
            {
                float gridDist = MathF.Sqrt(dx * dx + dz * dz);
                if (gridDist > loadMaxD) continue;

                var coord = new CellCoord(center.CellX + dx, center.CellZ + dz);
                ComputeCellApproachMetrics(
                    coord, playerX, playerZ, playerCellX, playerCellZ, cellSize,
                    out float cdx, out float cdz, out float contDist, out float borderDistM);

                _loaded.TryGetValue(coord, out LoadedCell? existing);
                bool stageBReady = IsStageBNeighborhoodReady(world.Terrain.StageBCoverage, coord.CellX, coord.CellZ);
                float forwardExtendM = 0f;
                if (isMoving && contDist > 1e-3f && moveDir2.LengthSquared() > 0.1f)
                {
                    float dirX = cdx / contDist;
                    float dirZ = cdz / contDist;
                    float moveDot = moveDir2.X * dirX + moveDir2.Y * dirZ;
                    float fwdDot = fwd2.LengthSquared() > 0.1f ? (fwd2.X * dirX + fwd2.Y * dirZ) : moveDot;
                    float coneDot = MathF.Max(moveDot, fwdDot * 0.85f);
                    float coneWeight = GodotMath.SmoothStep01(0.15f, 0.85f, coneDot);
                    forwardExtendM = 30.0f * speedBoost01 * coneWeight;
                }
                float lod1BorderLimitM = 42.0f + forwardExtendM;
                bool wantLod1 = contDist <= 1.45f
                    || borderDistM <= lod1BorderLimitM
                    || (existing != null && existing.LodStepM == 1 && contDist <= 1.72f);
                bool wantLod2 = !wantLod1 && (contDist <= lod2RadiusCells
                    || (existing != null && existing.LodStepM <= 2 && contDist <= lod2RadiusCells + 0.30f));
                int targetLod = wantLod1 ? 1
                    : wantLod2 ? 2
                    : 6;

                int cellFeatureRev = stageBReady
                    ? GetCellFeatureRevision(world.Terrain, coord)
                    : (existing != null ? existing.CellFeatureRevision : 0);
                int stateVersion = 0;
                if (stageBReady && world.Cells.TryGet(coord, out CellState? state) && state != null)
                {
                    if (immediateBootstrap)
                        world.Cells.SyncEcoFeaturesIfStale(world.Terrain, state);
                    stateVersion = state.Version;
                }

                int gridStep = StreamTerrainStep(world.Terrain, coord, targetLod, stageBReady);
                _desiredCells[coord] = (targetLod, stateVersion, cellFeatureRev, stageBReady, gridStep);
            }
        }

        foreach (var kv in _desiredCells)
        {
            CellCoord coord = kv.Key;
            int targetLod = kv.Value.TargetLod;
            int stateVersion = kv.Value.Version;
            int cellFeatureRev = kv.Value.CellFeatureRev;
            bool stageBReady = kv.Value.HasDetailedTerrainData;

            ComputeCellApproachMetrics(
                coord, playerX, playerZ, playerCellX, playerCellZ, cellSize,
                out float cdx, out float cdz, out float contDist, out float borderDistM);

            _loaded.TryGetValue(coord, out LoadedCell? existing);
            CellBoundaryMask boundaryMask = ComputeBoundaryMask(coord, targetLod);

            bool isLodUpgrade = existing == null || existing.LodStepM > targetLod;
            bool isStageBUpgrade = existing != null && !existing.HasDetailedTerrainData && stageBReady;
            bool isVersionRebuildOnly = existing != null && existing.LodStepM == targetLod
                && stageBReady
                && (existing.FeatureVersion != stateVersion || existing.CellFeatureRevision != cellFeatureRev);
            bool isWaterStageStale = existing != null
                && existing.HasDetailedTerrainData
                && existing.WaterStageRevision != currentWaterStageRev;
            bool isOuterEdgeStale = existing != null && existing.LodStepM == targetLod && kv.Value.GridStep <= 2
                && existing.BoundaryMask != boundaryMask;
            bool isFullRebuild = isLodUpgrade
                // Placement depends on the first published channel even if eco IDs are unchanged.
                || (existing != null && !ReferenceEquals(existing.FeatureWaterSource, world.Terrain.Unified2mHydrology))
                || (existing != null && (existing.LodStepM != targetLod || GridStepMeters(existing.GridHeights) != kv.Value.GridStep))
                || isVersionRebuildOnly
                || isStageBUpgrade;
            bool isTerrainOnlyRefresh = !isFullRebuild && isOuterEdgeStale;
            bool isWaterOnlyRefresh = !isFullRebuild && !isTerrainOnlyRefresh && isWaterStageStale;
            bool needsBuild = isFullRebuild || isTerrainOnlyRefresh || isWaterOnlyRefresh;

            if (needsBuild)
            {
                bool isNearLodUpgrade = isLodUpgrade && (targetLod == 1 || contDist <= 1.82f || borderDistM <= 74.0f);
                float coneBonus = contDist <= 1.25f ? -4.0f
                    : (contDist > 1e-3f && fwd2.LengthSquared() > 0.1f)
                        ? -1.6f * fwd2.Dot(new Vector2(cdx, cdz) / contDist)
                        : 0f;
                // Strictly prioritize near LOD1/LOD2 upgrades ahead of distant cells and eco/stage refreshes.
                float tierBonus = (isNearLodUpgrade && targetLod == 1) ? -25.0f
                    : isNearLodUpgrade ? -16.0f
                    : isLodUpgrade ? -6.0f
                    : isStageBUpgrade ? -2.0f
                    : (isVersionRebuildOnly || isWaterStageStale || isTerrainOnlyRefresh) ? 6.0f
                    : 0f;
                CellRebuildKind rebuildKind = isTerrainOnlyRefresh ? CellRebuildKind.TerrainOnly
                    : isWaterOnlyRefresh ? CellRebuildKind.WaterOnly
                    : CellRebuildKind.Full;
                _buildScratch.Add((coord, targetLod, stateVersion, cellFeatureRev, contDist + coneBonus + tierBonus, isNearLodUpgrade, rebuildKind, stageBReady));
            }
        }

        _buildScratch.Sort((a, b) => a.Priority.CompareTo(b.Priority));
    }

    private static int GridStepMeters(float[] heights)
        => CellSpanM / ((int)MathF.Sqrt(heights.Length) - 1);

    private static int StreamTerrainStep(TerrainField field, CellCoord coord, int lodStep, bool stageBReady)
    {
        if (lodStep == 1) return lodStep;
        if (field.Unified2mHydrology is not GpuWatershedCompute gpu) return lodStep;
        (Meter ox, Meter oz) = coord.OriginMeters();
        Meter span = WorldCellStore.CellSizeMeters;
        if (stageBReady && gpu.HasPublishedSurfaceWater(ox, oz, span)) return 1;
        if (lodStep > 2 && (gpu.HasPublishedSurfaceWater(ox - span, oz, span)
            || gpu.HasPublishedSurfaceWater(ox + span, oz, span)
            || gpu.HasPublishedSurfaceWater(ox, oz - span, span)
            || gpu.HasPublishedSurfaceWater(ox, oz + span, span)))
        {
            return 2;
        }
        return lodStep;
    }

    private bool TryGetCellGridState(CellCoord coord, out int gridStep, out int targetLod, out bool hasDetailedTerrainData)
    {
        if (_desiredCells.TryGetValue(coord, out var desired))
        {
            gridStep = desired.GridStep;
            targetLod = desired.TargetLod;
            hasDetailedTerrainData = desired.HasDetailedTerrainData;
            return true;
        }
        if (_loaded.TryGetValue(coord, out LoadedCell? loaded) && loaded.GridHeights != null && loaded.VSide >= 2)
        {
            gridStep = GridStepMeters(loaded.GridHeights);
            targetLod = loaded.LodStepM;
            hasDetailedTerrainData = loaded.HasDetailedTerrainData;
            return true;
        }
        gridStep = 0;
        targetLod = 0;
        hasDetailedTerrainData = false;
        return false;
    }

    private CellBoundaryMask ComputeBoundaryMask(CellCoord coord, int targetLod)
    {
        int effectiveGridStep = TryGetCellGridState(coord, out int ownGridStep, out _, out _)
            ? ownGridStep
            : targetLod;
        if (effectiveGridStep != 1 && effectiveGridStep != 2)
            return CellBoundaryMask.None;

        bool IsCoarserNeighbor(int dx, int dz)
        {
            var nb = new CellCoord(coord.CellX + dx, coord.CellZ + dz);
            return !TryGetCellGridState(nb, out int nbGridStep, out _, out _)
                || nbGridStep > effectiveGridStep;
        }

        byte coarserEdges = 0;
        if (IsCoarserNeighbor(-1, 0)) coarserEdges |= EdgeWestBit;
        if (IsCoarserNeighbor(1, 0)) coarserEdges |= EdgeEastBit;
        if (IsCoarserNeighbor(0, -1)) coarserEdges |= EdgeNorthBit;
        if (IsCoarserNeighbor(0, 1)) coarserEdges |= EdgeSouthBit;

        if (effectiveGridStep == 1)
        {
            bool IsUnrefinedNeighbor(int dx, int dz)
            {
                var nb = new CellCoord(coord.CellX + dx, coord.CellZ + dz);
                return TryGetCellGridState(nb, out _, out int nbTargetLod, out bool nbReady)
                    && (nbTargetLod > 2 || !nbReady);
            }

            byte unrefinedEdges = 0;
            if (IsUnrefinedNeighbor(-1, 0)) unrefinedEdges |= EdgeWestBit;
            if (IsUnrefinedNeighbor(1, 0)) unrefinedEdges |= EdgeEastBit;
            if (IsUnrefinedNeighbor(0, -1)) unrefinedEdges |= EdgeNorthBit;
            if (IsUnrefinedNeighbor(0, 1)) unrefinedEdges |= EdgeSouthBit;

            // A diagonal neighbor can be coarse or unrefined even when both edge neighbors refine.
            byte blockedCorners = 0;
            if (IsCoarserNeighbor(-1, -1) || IsUnrefinedNeighbor(-1, -1)) blockedCorners |= 1 << 0;
            if (IsCoarserNeighbor(1, -1) || IsUnrefinedNeighbor(1, -1)) blockedCorners |= 1 << 1;
            if (IsCoarserNeighbor(-1, 1) || IsUnrefinedNeighbor(-1, 1)) blockedCorners |= 1 << 2;
            if (IsCoarserNeighbor(1, 1) || IsUnrefinedNeighbor(1, 1)) blockedCorners |= 1 << 3;
            return new CellBoundaryMask(coarserEdges, unrefinedEdges, blockedCorners, 0);
        }

        byte lod2Corners = 0;
        if (IsCoarserNeighbor(-1, -1)) lod2Corners |= 1 << 0;
        if (IsCoarserNeighbor(1, -1)) lod2Corners |= 1 << 1;
        if (IsCoarserNeighbor(-1, 1)) lod2Corners |= 1 << 2;
        if (IsCoarserNeighbor(1, 1)) lod2Corners |= 1 << 3;
        return new CellBoundaryMask(coarserEdges, 0, 0, lod2Corners);
    }

    private CellSnapshot[] BuildCellSnapshots(TerrainField terrain, WorldCellStore cells, int buildCount)
    {
        var snapshots = new CellSnapshot[buildCount];
        for (int i = 0; i < buildCount; i++)
        {
            var (coord, targetLod, stateVersion, cellFeatureRev, _, _, _, stageBReady) = _buildScratch[i];
            WorldFeature[] featuresSnapshot = Array.Empty<WorldFeature>();
            BorderTreeSample[] borderTrees = Array.Empty<BorderTreeSample>();
            BorderObstacleSample[] borderObstacles = Array.Empty<BorderObstacleSample>();
            CellBoundaryMask boundaryMask = ComputeBoundaryMask(coord, targetLod);
            if (stageBReady)
            {
                if (cells.TryGet(coord, out CellState? state) && state != null)
                    featuresSnapshot = SnapshotFeatures(state.Features);
                CollectBorderFeatures(terrain, cells, coord, targetLod, out borderTrees, out borderObstacles);
            }
            snapshots[i] = new CellSnapshot(
                coord, targetLod, boundaryMask, stateVersion, cellFeatureRev,
                featuresSnapshot, borderTrees, borderObstacles, stageBReady);
        }
        return snapshots;
    }

    private void ReplaceCellWaterMesh(LoadedCell cell, PreparedCell prepared)
    {
        Node? oldWater = cell.FeaturesRoot.GetNodeOrNull("HydrologyWater");
        if (oldWater != null)
        {
            cell.FeaturesRoot.RemoveChild(oldWater);
            oldWater.QueueFree();
        }

        if (prepared.WaterVerts != null && prepared.WaterNormals != null
            && prepared.WaterCustom0 != null && prepared.WaterUvs2 != null
            && prepared.WaterIndices != null && prepared.WaterIndices.Length > 0
            && _assets?.HydrologyWaterMaterial != null)
        {
            AddWaterSurfaceMesh(
                cell.FeaturesRoot, "HydrologyWater",
                prepared.WaterVerts, prepared.WaterNormals, prepared.WaterCustom0,
                prepared.WaterUvs2, prepared.WaterIndices,
                _assets.HydrologyWaterMaterial);
        }
    }

    private void ApplyCellTerrainMetadata(LoadedCell cell, PreparedCell prepared, ArrayMesh terrainMesh)
    {
        ArrayMesh oldNative = cell.NativeTerrain;
        cell.NativeTerrain = terrainMesh;
        cell.TerrainMesh.Mesh = terrainMesh;
        if (oldNative != null && !ReferenceEquals(oldNative, terrainMesh) && IsInstanceValid(oldNative))
            oldNative.Dispose();

        cell.VSide = (int)MathF.Sqrt(prepared.GridHeights.Length);
        cell.GridHeights = prepared.GridHeights;
        cell.GridSurfaces = prepared.GridSurfaces;
        cell.ShoreSupport = prepared.ShoreSupport;
        cell.Shore = ShoreLookup.From(prepared);
        SnowGeometryRevision++;
        cell.GridNormals = prepared.Normals;
        cell.GridCustom1 = prepared.Custom1;
        cell.GridCustom3 = prepared.Custom3;
        cell.GridUvs2 = prepared.Uvs2;
        cell.BoundaryMask = prepared.BoundaryMask;
    }

    private void ApplyPreparedCell(PreparedCell prepared)
    {
        if (prepared.RebuildKind is CellRebuildKind.WaterOnly or CellRebuildKind.WaterAndTerrain)
        {
            if (!_loaded.TryGetValue(prepared.Coord, out LoadedCell? waterCell) || waterCell.LodStepM != prepared.LodStepM)
                return;

            ReplaceCellWaterMesh(waterCell, prepared);
            waterCell.WaterStageRevision = prepared.WaterStageRevision;
            if (prepared.RebuildKind == CellRebuildKind.WaterOnly)
                return;
        }

        if (prepared.RebuildKind is CellRebuildKind.TerrainOnly or CellRebuildKind.WaterAndTerrain)
        {
            if (!_loaded.TryGetValue(prepared.Coord, out LoadedCell? terrainCell) || terrainCell.LodStepM != prepared.LodStepM)
                return;

            ArrayMesh updatedTerrainMesh = BuildTerrainArrayMesh(
                prepared.Verts, prepared.Normals, prepared.Tangents, prepared.Colors,
                prepared.Uvs, prepared.Uvs2, prepared.Custom0, prepared.Custom1,
                prepared.Custom2, prepared.Custom3, prepared.Indices,
                terrainCell.NativeTerrain);
            ApplyCellTerrainMetadata(terrainCell, prepared, updatedTerrainMesh);
            return;
        }

        (Meter ox, Meter oz) = prepared.Coord.OriginMeters();
        double minX = ox.Meters().ToDisplayDouble();
        double minZ = oz.Meters().ToDisplayDouble();

        ArrayMesh terrainMesh = BuildTerrainArrayMesh(
            prepared.Verts, prepared.Normals, prepared.Tangents, prepared.Colors,
            prepared.Uvs, prepared.Uvs2, prepared.Custom0, prepared.Custom1,
            prepared.Custom2, prepared.Custom3, prepared.Indices);

        bool isNewCell = !_loaded.TryGetValue(prepared.Coord, out LoadedCell? entry);
        if (isNewCell || entry == null)
        {
            var root = new Node3D
            {
                Position = WorldToLocal(minX, 0.0, minZ),
            };
            var meshNode = new MeshInstance3D
            {
                MaterialOverride = _assets.TerrainMaterial,
                CastShadow = GeometryInstance3D.ShadowCastingSetting.On,
            };
            var featuresRoot = new Node3D();
            root.AddChild(meshNode);
            root.AddChild(featuresRoot);
            AddChild(root);

            entry = new LoadedCell
            {
                Coord = prepared.Coord,
                Root = root,
                TerrainMesh = meshNode,
                FeaturesRoot = featuresRoot,
            };
            _loaded[prepared.Coord] = entry;
        }

        ApplyCellTerrainMetadata(entry, prepared, terrainMesh);
        entry.TerrainMesh.CastShadow = prepared.LodStepM == 1
            ? GeometryInstance3D.ShadowCastingSetting.On
            : GeometryInstance3D.ShadowCastingSetting.Off;
        entry.MinXMeters = minX;
        entry.MinZMeters = minZ;
        entry.LodStepM = prepared.LodStepM;

        foreach (Node child in entry.FeaturesRoot.GetChildren())
        {
            // QueueFree alone retains the sibling name until end of frame;
            // RemoveChild ensures a later water-only update finds the replacement.
            entry.FeaturesRoot.RemoveChild(child);
            child.QueueFree();
        }
        entry.LodBuckets.Clear();

        foreach (PreparedBucket b in prepared.FeatureBuckets)
        {
            MultiMeshInstance3D? mmi = AddMultiMeshBucket(
                entry.FeaturesRoot, b.Mesh, b.Material, b.Transforms,
                colors: b.Colors,
                castShadow: b.CastShadow,
                visibilityRangeEndM: b.VisibilityRangeEndM,
                visibilityRangeEndMarginM: b.VisibilityRangeEndMarginM,
                lodBias: b.LodBias);
            if (mmi != null)
            {
                ApplyLodToBucketNode(mmi, b.LodCategory, b.VisibilityRangeEndM, b.VisibilityRangeEndMarginM);
                entry.LodBuckets.Add((mmi, b.LodCategory, b.VisibilityRangeEndM, b.VisibilityRangeEndMarginM));
            }
        }

        ReplaceCellWaterMesh(entry, prepared);

        entry.ExposedRootCount = prepared.ExposedRootCount;
        entry.GrassTuftCount = prepared.GrassTuftCount;
        entry.FeatureVersion = prepared.FeatureVersion;
        entry.CellFeatureRevision = prepared.CellFeatureRevision;
        entry.WaterStageRevision = prepared.WaterStageRevision;
        entry.FeatureWaterSource = prepared.FeatureWaterSource;
        entry.HasDetailedTerrainData = prepared.HasDetailedTerrainData;

        if (isNewCell)
            SeedLoadedCellBedHash(prepared.Coord, prepared.LodStepM);

        if (_terrainRef != null)
        {
            int cellTag = CellSourceTag(prepared.Coord);
            _pendingDynObstacleOps.Add(new PendingDynamicObstacleOp(
                cellTag,
                prepared.DynamicLogs.Count > 0 ? prepared.DynamicLogs : null));
        }
    }

    /// <summary>Asynchronous, 1-cell-per-frame terrain and fitted-feature rebuild for L3 (54 m) cells affected by live bed changes.</summary>
    public void RebuildDirtyBedCells(TerrainWorld? world, IReadOnlyList<CellCoord>? dirtyCoords)
    {
        if (world == null)
            return;

        _terrainRef = world.Terrain;
        if (dirtyCoords != null)
        {
            for (int i = 0; i < dirtyCoords.Count; i++)
            {
                CellCoord coord = dirtyCoords[i];
                if (_loaded.ContainsKey(coord) && _pendingDirtyBedSet.Add(coord))
                    _pendingDirtyBedCells.Enqueue(coord);
            }
        }

        if (_readyDirtyBedQueue.TryDequeue(out PreparedCell? ready))
        {
            _dirtyBedTaskInFlight = false;
            double dirtyCellSize = WorldCellStore.CellSizeMeters.Meters().ToDisplayDouble();
            if (ready.RebuildGeneration != Volatile.Read(ref _rebuildGeneration))
            {
                // Stale dirty-bed completion from before RebuildLoadedCells: discard cleanly.
            }
            else if (ready.Failed)
            {
                GD.PrintErr($"[TerrainStreamer3D] Dirty-bed cell ({ready.Coord.CellX},{ready.Coord.CellZ}) failed: {ready.ErrorMessage}");
            }
            else if (!ReferenceEquals(ready.FeatureWaterSource, world.Terrain.Unified2mHydrology)
                || ready.BedRevision != GetCellBedRevision(world.Terrain, ready.Coord, dirtyCellSize))
            {
                if (_loaded.ContainsKey(ready.Coord) && _pendingDirtyBedSet.Add(ready.Coord))
                    _pendingDirtyBedCells.Enqueue(ready.Coord);
            }
            else if (_loaded.TryGetValue(ready.Coord, out LoadedCell? entry) && entry.LodStepM == ready.LodStepM)
            {
                bool liveStateAdvanced = ready.HasDetailedTerrainData
                    && ((world.Cells.TryGet(ready.Coord, out CellState? liveState) && liveState != null && liveState.Version > ready.FeatureVersion)
                        || GetCellFeatureRevision(world.Terrain, ready.Coord) > ready.CellFeatureRevision);
                if (entry.FeatureVersion > ready.FeatureVersion
                    || entry.CellFeatureRevision > ready.CellFeatureRevision
                    || liveStateAdvanced
                    || entry.HasDetailedTerrainData != ready.HasDetailedTerrainData
                    || entry.WaterStageRevision > ready.WaterStageRevision
                    || ready.BoundaryMask != ComputeBoundaryMask(ready.Coord, ready.LodStepM))
                {
                    if (_pendingDirtyBedSet.Add(ready.Coord))
                        _pendingDirtyBedCells.Enqueue(ready.Coord);
                }
                else
                {
                    ApplyPreparedCell(ready);
                }
            }
        }

        if (_dirtyBedTaskInFlight || _pendingDirtyBedCells.Count == 0)
            return;

        while (_pendingDirtyBedCells.Count > 0)
        {
            CellCoord coord = _pendingDirtyBedCells.Dequeue();
            _pendingDirtyBedSet.Remove(coord);
            if (!_loaded.TryGetValue(coord, out LoadedCell? entry))
                continue;

            int stepM = entry.LodStepM;
            CellBoundaryMask boundaryMask = ComputeBoundaryMask(coord, stepM);
            int featureVer = entry.FeatureVersion;
            int cellFeatureRev = entry.CellFeatureRevision;
            double cellSize = WorldCellStore.CellSizeMeters.Meters().ToDisplayDouble();
            WorldFeature[] featuresSnapshot = Array.Empty<WorldFeature>();
            if (entry.HasDetailedTerrainData)
            {
                if (!world.Cells.TryGet(coord, out CellState? state) || state == null)
                    continue; // A loaded cell awaiting a state is handled by the normal stream.
                featuresSnapshot = SnapshotFeatures(state.Features);
                featureVer = state.Version;
                cellFeatureRev = GetCellFeatureRevision(world.Terrain, coord);
            }

            TerrainField terrain = world.Terrain;
            WorldCellStore cellStore = world.Cells;
            int bedRev = GetCellBedRevision(terrain, coord, cellSize);
            bool useCoarseStartupFallback = !entry.HasDetailedTerrainData;
            IUnified2mHydrologySource? dirtySource = world.Terrain.Unified2mHydrology;
            int dirtyRebuildGen = Volatile.Read(ref _rebuildGeneration);

            _dirtyBedTaskInFlight = true;
            _ = RunTrackedBackgroundTask(() =>
            {
                try
                {
                    if (_disposed)
                        return;
                    BorderTreeSample[] borderTrees = Array.Empty<BorderTreeSample>();
                    BorderObstacleSample[] borderObstacles = Array.Empty<BorderObstacleSample>();
                    if (!useCoarseStartupFallback)
                        CollectBorderFeatures(terrain, cellStore, coord, stepM, out borderTrees, out borderObstacles);

                    PreparedCell prepared = PrepareCellData(
                        terrain, coord, stepM, boundaryMask, featureVer,
                        cellFeatureRev, featuresSnapshot, borderTrees, borderObstacles, useCoarseStartupFallback);
                    prepared.FeatureWaterSource = dirtySource;
                    prepared.BedRevision = bedRev;
                    prepared.RebuildGeneration = dirtyRebuildGen;
                    if (!_disposed)
                        _readyDirtyBedQueue.Enqueue(prepared);
                }
                catch (Exception ex)
                {
                    if (!_disposed)
                    {
                        _readyDirtyBedQueue.Enqueue(new PreparedCell
                        {
                            Coord = coord,
                            LodStepM = stepM,
                            BoundaryMask = boundaryMask,
                            FeatureVersion = featureVer,
                            CellFeatureRevision = cellFeatureRev,
                            FeatureWaterSource = dirtySource,
                            BedRevision = bedRev,
                            HasDetailedTerrainData = !useCoarseStartupFallback,
                            RebuildGeneration = dirtyRebuildGen,
                            Failed = true,
                            ErrorMessage = ex.Message,
                        });
                    }
                }
            });
            break;
        }
    }

    private void LogBootstrapLod1Totals()
    {
        int totalRoots = 0;
        int totalGrass = 0;
        foreach (LoadedCell c in _loaded.Values)
        {
            if (c.LodStepM == 1)
            {
                totalRoots += c.ExposedRootCount;
                totalGrass += c.GrassTuftCount;
            }
        }
        GD.Print($"[TerrainStreamer3D] Bootstrap LOD1 totals: cells={_loaded.Count}, exposedRoots={totalRoots}, grassTufts={totalGrass}");
    }
}
