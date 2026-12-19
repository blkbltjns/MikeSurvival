using System;
using System.Collections.Generic;
using System.Diagnostics;
using System.Runtime.ExceptionServices;
using System.Runtime.InteropServices;
using System.Threading;
using MikeSurvival.Model;

namespace MikeSurvival.GpuCompute;

public sealed partial class GpuWatershedCompute
{
    public string ProfileOneCanonicalMinute(RockiesWeatherModel weather, WorldTimeSeconds worldTimeSec)
    {
        return RunOnGpuThread(() =>
        {
            ResidentSubBasin b = EnsurePrimaryBasinOnWorker();
            var sw = Stopwatch.StartNew();
            AdvanceSingleBasinMinutesOnWorker(
                b,
                1,
                weather,
                worldTimeSec,
                UnifiedWatershedConstants.CanonicalSurfaceFlowSubstepsPerMinute);
            double elapsedMs = sw.Elapsed.TotalMilliseconds;
            int activeCells = Volatile.Read(ref b.ActiveCellsCount);
            GpuAdaptiveControl ctrl = activeCells > 0 ? ReadAdaptiveControl(b) : default;
            unsafe
            {
                return $"coupledMinute={elapsedMs:F2}ms hydraulicSteps={LastHydraulicSteps} activeParents={ctrl.ActiveParents} activeCells={activeCells} W0={ctrl.LevelCounts[0]} W1={ctrl.LevelCounts[1]} W2={ctrl.LevelCounts[2]} W3={ctrl.LevelCounts[3]} W4={ctrl.LevelCounts[4]} W5={ctrl.LevelCounts[5]} lastTickBedDonors={ctrl.BedDonorCount} lastTickBedGathers={ctrl.BedGatherCount}";
            }
        });
    }

    public uint ReadActiveTileCount()
    {
        return RunOnGpuThread(() =>
        {
            if (_primaryBasin == null)
                return 0u;
            Span<byte> countBytes = stackalloc byte[4];
            _vk!.BufferGetData(_primaryBasin.BufTileList!, 0UL, countBytes);
            return BitConverter.ToUInt32(countBytes);
        });
    }

    /// <summary>
    /// Advances the active primary 2 m watershed using ONE fixed canonical cadence (1-minute vertical +
    /// adaptive half-metre wet meshes with 0.0625 s hydraulic steps).
    /// </summary>
    public void AdvanceCanonicalMinutes(
        int minuteCount,
        RockiesWeatherModel weather,
        WorldTimeSeconds startWorldTimeSec,
        int surfaceFlowSubstepsPerMinute = UnifiedWatershedConstants.CanonicalSurfaceFlowSubstepsPerMinute,
        UnifiedSubBasinId? basinId = null)
    {
        if (minuteCount <= 0)
            return;
        if (weather == null)
            throw new ArgumentNullException(nameof(weather));

        RunOnGpuThread(() =>
        {
            bool paged = basinId.HasValue && _pages.ContainsKey(basinId.Value);
            var target = basinId.HasValue ? RestoreOnWorker(basinId.Value) : EnsurePrimaryBasinOnWorker();
            try
            {
                if (_activeOnly || basinId.HasValue)
                    CheckClock(target, startWorldTimeSec);
                AdvanceSingleBasinMinutesOnWorker(
                    target,
                    minuteCount,
                    weather,
                    startWorldTimeSec,
                    surfaceFlowSubstepsPerMinute);
            }
            finally
            {
                if (paged && _routingFault == null)
                    PageOutOnWorker(target.Descriptor.Id);
            }
        });
    }

    // Batches history binding, single paged-basin restore, and multi-minute replay into one worker call.
    internal bool ReplayMinutesOnWorker(
        UnifiedSubBasinId id,
        WatershedRoutingHistory history,
        long endMinute,
        Func<bool> superseded,
        out WaterColumnInput? missing)
    {
        ArgumentNullException.ThrowIfNull(history);
        ArgumentNullException.ThrowIfNull(superseded);
        WaterColumnInput? missingLocal = null;
        bool completed = RunOnGpuThread(() =>
        {
            if (superseded())
                return false;
            missingLocal = BindHistoryOnWorker(id, history);
            if (missingLocal.HasValue)
                return false;

            bool wasPaged = !_residentBasins.TryGetValue(id, out ResidentSubBasin? resident);
            long first = wasPaged ? _pages[id].State.Basin.LastCanonicalMinute : resident!.LastCanonicalMinute;
            if (first < 0L || first > endMinute)
                throw new InvalidOperationException($"Watershed {id} is at minute {first}, cannot replay to {endMinute}.");
            if (first == endMinute)
                return true;

            ResidentSubBasin target = wasPaged ? RestoreOnWorker(id) : resident!;
            try
            {
                double minuteSeconds = UnifiedWatershedConstants.CanonicalVerticalDtSeconds.Seconds().ToDisplayDouble();
                for (long minute = first; minute < endMinute; ++minute)
                {
                    if (superseded())
                        return false;
                    AdvanceSingleBasinMinutesOnWorker(
                        target,
                        1,
                        history.At(minute),
                        WorldTimeSeconds.Seconds(minute * minuteSeconds),
                        UnifiedWatershedConstants.CanonicalSurfaceFlowSubstepsPerMinute);
                }
                return true;
            }
            finally
            {
                if (wasPaged && _routingFault == null && _residentBasins.ContainsKey(id))
                    PageOutOnWorker(id);
            }
        });
        missing = missingLocal;
        return completed;
    }

    private static void CheckClock(ResidentSubBasin target, WorldTimeSeconds start)
    {
        if (start.Seconds().ToDisplayDouble() != target.LastCanonicalMinute
            * UnifiedWatershedConstants.CanonicalVerticalDtSeconds.Seconds().ToDisplayDouble())
        {
            throw new InvalidOperationException($"Watershed {target.Descriptor.Id} needs replay starting at minute {target.LastCanonicalMinute}.");
        }
    }

    public void AdvanceAllResidentCanonicalMinutes(
        int minuteCount,
        RockiesWeatherModel weather,
        WorldTimeSeconds startWorldTimeSec,
        int surfaceFlowSubstepsPerMinute)
    {
        if (minuteCount <= 0)
            return;
        if (weather == null)
            throw new ArgumentNullException(nameof(weather));

        RunOnGpuThread(() => AdvanceAllResidentCanonicalMinutesOnWorker(
            minuteCount,
            weather,
            startWorldTimeSec,
            surfaceFlowSubstepsPerMinute));
    }

    private void AdvanceAllResidentCanonicalMinutesOnWorker(
        int minuteCount,
        RockiesWeatherModel weather,
        WorldTimeSeconds startWorldTimeSec,
        int surfaceFlowSubstepsPerMinute)
    {
        if (_residentBasins.Count == 0 && _pages.Count == 0)
            return;
        var order = new List<UnifiedSubBasinId>(_residentBasins.Count + _pages.Count);
        order.AddRange(_residentBasins.Keys);
        order.AddRange(_pages.Keys);
        var protectedIds = new HashSet<UnifiedSubBasinId>(order);

        double dtVertSeconds = UnifiedWatershedConstants.CanonicalVerticalDtSeconds.Seconds().ToDisplayDouble();
        long startMinute = (long)Math.Floor(startWorldTimeSec.Seconds().ToDisplayDouble() / dtVertSeconds);
        // Analysis only. Upload each spilled watershed once per batch and pin all queued basins against CPU eviction.
        for (int offset = 0; offset < minuteCount; offset += 360)
        {
            int count = Math.Min(360, minuteCount - offset);
            foreach (var id in order)
            {
                bool wasPaged = _pages.ContainsKey(id);
                var b = RestoreOnWorker(id);
                long first = Math.Max(startMinute + offset, b.LastCanonicalMinute);
                long end = startMinute + offset + count;
                if (first < end)
                {
                    AdvanceSingleBasinMinutesOnWorker(
                        b,
                        (int)(end - first),
                        weather,
                        WorldTimeSeconds.Seconds(first * dtVertSeconds),
                        surfaceFlowSubstepsPerMinute);
                }
                if (wasPaged)
                    PageOutOnWorker(id, protectedIds);
            }
        }
    }

    private void AdvanceSingleBasinMinutesOnWorker(
        ResidentSubBasin b,
        int minuteCount,
        RockiesWeatherModel weather,
        WorldTimeSeconds startWorldTimeSec,
        int surfaceFlowSubstepsPerMinute,
        LiveRoutingPacer? pacer = null)
    {
        float dtVertSeconds = (float)UnifiedWatershedConstants.CanonicalVerticalDtSeconds.Seconds().ToDisplayDouble();
        if (b.AwaitingInput)
            throw new WaterInputUnavailableException();
        if (surfaceFlowSubstepsPerMinute < UnifiedWatershedConstants.CanonicalSurfaceFlowSubstepsPerMinute)
            throw new ArgumentOutOfRangeException(nameof(surfaceFlowSubstepsPerMinute), "Surface steps must cover the minute at 0.0625 s or finer.");

        double startSec = startWorldTimeSec.Seconds().ToDisplayDouble();
        for (int m = 0; m < minuteCount; m++)
        {
            long startedTimestampTicks = Stopwatch.GetTimestamp();
            WorldTimeSeconds wt = WorldTimeSeconds.Seconds(startSec + m * dtVertSeconds);
            byte[] forcing = BuildWeatherGrid(b, weather, wt, null, dtVertSeconds, 0u);
            AdvanceCoupledMinute(b, forcing, surfaceFlowSubstepsPerMinute, pacer);
            b.LastCanonicalMinute = (long)Math.Floor(startSec / dtVertSeconds) + m + 1;
            ReplayInputs(b);
            MinuteTiming?.Invoke(b.Descriptor.Id, m + 1, minuteCount, Stopwatch.GetElapsedTime(startedTimestampTicks));
            RoutingBatchCompleted?.Invoke(b.Descriptor.Id, m + 1, minuteCount);
        }
    }

    private bool NeedsPrimaryPublication(ResidentSubBasin primary)
        => _unpublishedTerrainInput
        || _publishedMinute != primary.LastCanonicalMinute
        || _snapshots.Length != 1
        || !ReferenceEquals(_snapshots[0], primary.Published)
        || !AreSnapshotsCurrent(_snapshots);

    /// <summary>
    /// Advances and publishes only the selected watershed on the GPU worker.
    /// The live clipmap leaves cells without a current solution unassigned.
    /// </summary>
    public void ExecuteAsyncLiveTickAndPack(
        double playerXMeters,
        double playerZMeters,
        float interpAlpha,
        int canonicalMinutesToAdvance,
        RockiesWeatherModel weatherSnapshot,
        WorldTimeSeconds startWorldTimeSec,
        bool publishHydrology,
        bool repackClipmap,
        long routingDeadlineTimestampTicks = 0L)
    {
        if (Thread.CurrentThread != _gpuThread)
            throw new InvalidOperationException("ExecuteAsyncLiveTickAndPack must run on Watershed2m-GPU worker thread.");

        if (_primaryBasin == null)
            return;

        var sw = Stopwatch.StartNew();
        var primary = _primaryBasin;
        if (!_activeOnly)
        {
            _activeOnly = true;
            WithdrawAllPublicationsOnWorker();
            publishHydrology = true;
        }
        if (canonicalMinutesToAdvance > 0)
        {
            ArgumentNullException.ThrowIfNull(weatherSnapshot);
            CheckClock(primary, startWorldTimeSec);
            bool paced = canonicalMinutesToAdvance == 1 && routingDeadlineTimestampTicks > Stopwatch.GetTimestamp();
            if (paced && NeedsPrimaryPublication(primary))
                PublishResidentHydrologyOnWorker();
            const int steps = UnifiedWatershedConstants.CanonicalSurfaceFlowSubstepsPerMinute;
            var pacer = paced
                ? new LiveRoutingPacer(
                    this,
                    routingDeadlineTimestampTicks,
                    steps,
                    new LivePublisher(this, playerXMeters, playerZMeters, repackClipmap))
                : null;
            AdvanceSingleBasinMinutesOnWorker(
                primary,
                canonicalMinutesToAdvance,
                weatherSnapshot,
                startWorldTimeSec,
                steps,
                pacer);
        }

        // A page crossing requests synchronization even when both pages drain
        // to this same outlet. Do not invalidate water meshes just for motion.
        if (canonicalMinutesToAdvance > 0 || (publishHydrology && NeedsPrimaryPublication(primary)))
            PublishResidentHydrologyOnWorker();

        if (repackClipmap)
        {
            LiveClipmapSnapshot snap = PackCompositedClipmapOnWorker(
                playerXMeters,
                playerZMeters,
                interpAlpha,
                sw.Elapsed.TotalMilliseconds);
            _latestClipmapSnapshot = snap;
        }
    }

    // Manages its own compute lists explicitly around groundwater and weather passes.
    private float RecordVerticalPass(ResidentSubBasin b, float intervalSeconds, bool seasonal = false)
    {
        if (b.InBasinTileCount == 0u)
            return intervalSeconds;
        VulkanComputeDevice vk = _vk!;
        int srcDyn = b.CurrBuf;
        b.PrevBuf = srcDyn;
        int dstDyn = 1 - srcDyn;
        float durationSeconds = RecordGroundwaterPass(b, srcDyn, dstDyn, seasonal, intervalSeconds);

        vk.ComputeListBegin();
        vk.BindPipeline(_pipelineVerticalWeather!);
        vk.BindDescriptorSet(b.VerticalDescriptor(srcDyn, dstDyn));
        vk.Dispatch(Math.Min(b.InBasinTileCount, 32768u), (b.InBasinTileCount + 32767u) / 32768u, 1u);
        vk.ComputeListEnd();

        b.Published = null;
        b.CurrBuf = dstDyn;
        return durationSeconds;
    }

    private void AdvanceCoupledMinute(
        ResidentSubBasin b,
        byte[] forcing,
        int nominalSteps,
        LiveRoutingPacer? pacer)
    {
        var vk = _vk!;
        double minuteSeconds = UnifiedWatershedConstants.CanonicalVerticalDtSeconds.Seconds().ToDisplayDouble();
        double elapsedSeconds = 0.0;
        int refinement = 1;
        LastHydraulicSteps = 0;
        pacer ??= new LiveRoutingPacer(this, 0L, nominalSteps, null);
        pacer.BeginBasin();

        // Round a base clock once. A requested dyadic refinement must
        // partition exactly the same physical steps as a wave refinement.
        int baseSteps = nominalSteps;
        while ((baseSteps & 1) == 0 && baseSteps / 2 >= UnifiedWatershedConstants.CanonicalSurfaceFlowSubstepsPerMinute)
        {
            baseSteps /= 2;
            refinement *= 2;
        }
        int remainingBaseTicks = baseSteps;
        bool outletCredited = false;
        try
        {
            while (elapsedSeconds < minuteSeconds)
            {
                // The minute's atmospheric rates stay fixed. Round downward in binary32 so
                // elapsedSeconds + proposal never overshoots minuteSeconds by 1 ULP.
                float proposalSeconds = (float)Math.Min(minuteSeconds / 4.0, minuteSeconds - elapsedSeconds);
                if (elapsedSeconds + proposalSeconds > minuteSeconds && proposalSeconds > 0f)
                    proposalSeconds = MathF.BitDecrement(proposalSeconds);

                MemoryMarshal.AsRef<GpuVertParams>(forcing.AsSpan()).DtSeconds = proposalSeconds;
                vk.BufferUpdate(b.BufVertParams!, 0UL, forcing);
                if (elapsedSeconds == 0.0)
                {
                    vk.ComputeListBegin();
                    vk.BindPipeline(_pipelineResetOutlets!);
                    vk.BindDescriptorSet(b.DescriptorSetResetOutlets!);
                    vk.Dispatch(1u, 1u, 1u);
                    vk.ComputeListEnd();
                }

                float durationSeconds = RecordVerticalPass(b, proposalSeconds, seasonal: false);
                if (elapsedSeconds + durationSeconds <= elapsedSeconds || elapsedSeconds + durationSeconds > minuteSeconds)
                    throw new InvalidOperationException("Groundwater clock exceeded the minute boundary.");

                int windowBaseTicks = checked((int)Math.Ceiling((double)durationSeconds * baseSteps / minuteSeconds));
                int ticks = checked(windowBaseTicks * refinement);
                int extraBaseTicks = Math.Max(0, windowBaseTicks - remainingBaseTicks);
                if (extraBaseTicks > 0)
                    pacer.Extend(checked(extraBaseTicks * refinement));
                remainingBaseTicks = Math.Max(0, remainingBaseTicks - windowBaseTicks);

                uint activeTileCount = BuildActiveTileList(b);
                bool recordOutletCredit = elapsedSeconds + durationSeconds >= minuteSeconds
                    && b.Descriptor.OutletFaces.Count > 0;
                int clockFactor = RouteWaterAndSediment(
                    b,
                    durationSeconds / ticks,
                    ticks,
                    pacer,
                    elapsedSeconds == 0.0,
                    activeTileCount,
                    recordOutletCredit,
                    out bool stepOutletCredited);
                if (stepOutletCredited)
                    outletCredited = true;
                if (clockFactor > 1 && remainingBaseTicks > 0)
                    pacer.Extend(checked((clockFactor - 1) * remainingBaseTicks * refinement));
                refinement = checked(refinement * clockFactor);
                elapsedSeconds += durationSeconds;
            }

            // Credit the total outlet volume once, including if the final exchange was completely dry.
            if (b.Descriptor.OutletFaces.Count > 0 && !outletCredited)
            {
                var creditPush = default(SurfaceUtilPush);
                vk.ComputeListBegin();
                vk.BindPipeline(_pipelineSurfaceUtils[(int)SurfaceUtilPhase.OutletCredit]!);
                vk.BindDescriptorSet(b.SurfaceFlowDescriptor(b.ActiveBank, b.CurrBuf));
                vk.PushConstants(MemoryMarshal.AsBytes(MemoryMarshal.CreateReadOnlySpan(ref creditPush, 1)));
                Dispatch1D((uint)b.Descriptor.OutletFaces.Count);
                vk.ComputeListEnd();
                vk.SubmitAndSync();
            }
            LastRoutingWait = pacer.WaitTime;
            LastPacedSubmissions = pacer.Submissions;
        }
        catch (Exception error)
        {
            // A partially advanced resident cannot be saved or resumed.
            // An unpublished startup candidate is freed by its own loader.
            if (_residentBasins.TryGetValue(b.Descriptor.Id, out var current) && ReferenceEquals(current, b))
                _routingFault = ExceptionDispatchInfo.Capture(error);
            throw;
        }
    }

    private GpuAdaptiveControl InitializeRoutingWindow(
        ResidentSubBasin b,
        bool firstWindow,
        int substeps,
        uint activeTileCount,
        uint maxLevel,
        LiveRoutingPacer pacer)
    {
        var vk = _vk!;
        vk.ComputeListBegin();
        RecordReclassifyEval(
            b,
            initMode: true,
            firstWindow: firstWindow,
            currentTick: 0u,
            maxLevel: maxLevel,
            activeTileCount: activeTileCount);

        GpuAdaptiveControl ctrl;
        if (b.Sparse && Volatile.Read(ref b.CommittedCells) < b.CellCapacity)
        {
            ctrl = SubmitAndReadAdaptiveControl(b);
            CheckAdaptiveOverflow(in ctrl);
            if (ctrl.TotalCellsNeeded > (uint)b.CellCapacity)
                throw new InsufficientMemoryException($"Adaptive surface cells required {ctrl.TotalCellsNeeded} across {ctrl.ActiveParents} active parents, addressable {b.CellCapacity}.");
            if ((int)ctrl.TotalCellsNeeded > Volatile.Read(ref b.CommittedCells))
                BackCells(b, (int)ctrl.TotalCellsNeeded);
            vk.ComputeListBegin();
        }

        RecordReclassifyRebuild(b, initMode: true, firstWindow: firstWindow, currentTick: 0u);
        b.ActiveBank ^= 1;
        ctrl = SubmitAndReadAdaptiveControl(b);
        CheckAdaptiveOverflow(in ctrl);
        if (ctrl.TotalCellsNeeded > (uint)b.CellCapacity)
            throw new InsufficientMemoryException($"Adaptive surface cells required {ctrl.TotalCellsNeeded} across {ctrl.ActiveParents} active parents, addressable {b.CellCapacity}.");

        Volatile.Write(ref b.ActiveCellsCount, (int)ctrl.ActiveCells);
        b.BedEpoch = ctrl.BedEpoch;
        int totalHostTicks = checked((int)(ctrl.Ticks - ctrl.TickOffset));
        if (totalHostTicks > substeps)
            pacer.Extend(totalHostTicks - substeps);
        return ctrl;
    }

    private void ExecuteHydraulicSubstepBlock(
        ResidentSubBasin b,
        int executed,
        int blockTicks,
        int totalHostTicks,
        uint activeW0Parents,
        uint erodibleW0Parents,
        ref int knownBedUsed,
        LiveRoutingPacer pacer,
        out bool listOpen)
    {
        var vk = _vk!;
        long maxBlockBedNew = erodibleW0Parents == 0u
            ? 0L
            : Math.Min(5L * activeW0Parents, (2L * blockTicks * (blockTicks + 1L) + 1L) * erodibleW0Parents);
        long needBedBound = (long)knownBedUsed + maxBlockBedNew;
        if (b.Sparse && b.CommittedBed < b.BedCapacity && erodibleW0Parents > 0u && needBedBound > b.CommittedBed)
        {
            int targetBed = (int)Math.Min(b.BedCapacity, needBedBound);
            // Pre-commit up to 32 MiB (524,288 slots = 2 sparse blocks) of headroom once before the block
            // so all substeps run fence-free without per-substep AdmitBed stalls.
            if ((long)targetBed - b.CommittedBed <= 524_288L)
                BackBed(b, targetBed);
        }
        bool sparseBedNeedsCheck = b.Sparse && b.CommittedBed < b.BedCapacity && erodibleW0Parents > 0u
            && needBedBound > b.CommittedBed;

        var surfaceSet = b.SurfaceFlowDescriptor(b.ActiveBank, b.CurrBuf);
        pacer.BeginBlock();
        vk.ComputeListBegin();
        listOpen = true;

        for (int local = 0; local < blockTicks; local++)
        {
            if (!listOpen)
            {
                vk.ComputeListBegin();
                listOpen = true;
            }

            int stepIdx = executed + local;
            var clockPush = new SurfaceUtilPush { TickIndex = (uint)stepIdx, SyncFlags = 0u };

            // WaveClockPrep: GPU clock / dyadic wave refinement + bedload epoch/indirect reset.
            vk.BindPipeline(_pipelineSurfaceUtils[(int)SurfaceUtilPhase.WaveClockPrep]!);
            vk.BindDescriptorSet(surfaceSet);
            vk.PushConstants(MemoryMarshal.AsBytes(MemoryMarshal.CreateReadOnlySpan(ref clockPush, 1)));
            vk.Dispatch(1u, 1u, 1u);
            vk.ComputeListAddBarrier();

            // Predict -> Resist -> DonorLimitShields -> Continuity -> SoilReduce (all 0 B push constants).
            vk.BindPipeline(_pipelineSurfaceFlow[(int)SurfaceFlowPhase.Predict]!);
            vk.BindDescriptorSet(surfaceSet);
            vk.DispatchIndirect(b.BufAdaptiveCtrl!, SurfaceFlowDispOffset);
            vk.ComputeListAddBarrier();

            vk.BindPipeline(_pipelineSurfaceFlow[(int)SurfaceFlowPhase.Resist]!);
            vk.BindDescriptorSet(surfaceSet);
            vk.DispatchIndirect(b.BufAdaptiveCtrl!, SurfaceFlowDispOffset);
            vk.ComputeListAddBarrier();

            vk.BindPipeline(_pipelineSurfaceFlow[(int)SurfaceFlowPhase.DonorLimitShields]!);
            vk.BindDescriptorSet(surfaceSet);
            vk.DispatchIndirect(b.BufAdaptiveCtrl!, SurfaceFlowDispOffset);
            vk.ComputeListAddBarrier();

            vk.BindPipeline(_pipelineSurfaceFlow[(int)SurfaceFlowPhase.Continuity]!);
            vk.BindDescriptorSet(surfaceSet);
            vk.DispatchIndirect(b.BufAdaptiveCtrl!, SurfaceFlowDispOffset);
            vk.ComputeListAddBarrier();

            vk.BindPipeline(_pipelineSurfaceFlow[(int)SurfaceFlowPhase.SoilReduce]!);
            vk.BindDescriptorSet(surfaceSet);
            vk.DispatchIndirect(b.BufAdaptiveCtrl!, SoilDispOffset);
            vk.ComputeListAddBarrier(afterIndirect: erodibleW0Parents == 0u);

            if (erodibleW0Parents > 0u)
            {
                if (sparseBedNeedsCheck)
                {
                    AdmitBed(b, ref knownBedUsed);
                    sparseBedNeedsCheck = b.CommittedBed < b.BedCapacity
                        && ((long)knownBedUsed + maxBlockBedNew > b.CommittedBed);
                }
                RecordBedload(b);
            }

            pacer.RecordExecutedStep();
            bool finalStepOfBlock = (local + 1 == blockTicks);
            bool finalStepOfWindow = (stepIdx + 1 == totalHostTicks) && finalStepOfBlock;
            if (pacer.IsYieldDue(finalStepOfWindow) && !(pacer.IsUnpaced && finalStepOfBlock))
            {
                vk.ComputeListEnd();
                listOpen = false;
                vk.SubmitAndSync();
                pacer.YieldToGraphics();
                pacer.Display?.Capture(b, LastHydraulicSteps + stepIdx + 1);
            }
        }
    }

    private unsafe bool EvaluateAndRebuildMidWindow(
        ResidentSubBasin b,
        int executed,
        uint maxLevel,
        bool evalFused,
        bool dtRefined,
        ref GpuAdaptiveControl ctrl,
        ref uint activeW0Parents,
        ref uint erodibleW0Parents,
        ref int knownBedUsed)
    {
        var vk = _vk!;
        // The last block can gain ticks if a peak steepens the wave bound.
        if (!evalFused)
        {
            vk.ComputeListBegin();
            RecordReclassifyEval(
                b,
                initMode: false,
                firstWindow: false,
                currentTick: (uint)executed,
                maxLevel: maxLevel);
            ctrl = SubmitAndReadAdaptiveControl(b);
            CheckAdaptiveOverflow(in ctrl);
        }

        bool needRebuild = dtRefined
            || ctrl.ChangedParents != 0u
            || ctrl.DryCollarWetted != 0u
            || ctrl.DryFrontierHits != 0u;
        if (!needRebuild)
            return false;

        if (ctrl.TotalCellsNeeded > (uint)b.CellCapacity)
            throw new InsufficientMemoryException($"Adaptive surface cells required {ctrl.TotalCellsNeeded}, addressable {b.CellCapacity}.");
        if (b.Sparse && (int)ctrl.TotalCellsNeeded > Volatile.Read(ref b.CommittedCells))
            BackCells(b, (int)ctrl.TotalCellsNeeded);

        vk.ComputeListBegin();
        RecordReclassifyRebuild(b, initMode: false, firstWindow: false, currentTick: (uint)executed);
        b.ActiveBank ^= 1;
        ctrl = SubmitAndReadAdaptiveControl(b);
        CheckAdaptiveOverflow(in ctrl);
        Volatile.Write(ref b.ActiveCellsCount, (int)ctrl.ActiveCells);
        if (ctrl.ActiveCells == 0u)
            return true;

        activeW0Parents = ctrl.LevelCounts[0] / 16u;
        erodibleW0Parents = ctrl.ErodibleHalfMeterParents;
        knownBedUsed = (int)ctrl.BedSlotsUsed;
        return false;
    }

    private unsafe int RouteWaterAndSediment(
        ResidentSubBasin b,
        float dtSeconds,
        int substeps,
        LiveRoutingPacer pacer,
        bool firstWindow,
        uint activeTileCount,
        bool recordOutletCredit,
        out bool outletCredited)
    {
        var vk = _vk!;
        outletCredited = false;
        // No active tiles and no retained active surface cells means every hydraulic dispatch would be empty.
        if (activeTileCount == 0u && Volatile.Read(ref b.ActiveCellsCount) == 0)
        {
            pacer.Skip(substeps);
            return 1;
        }

        var surfaceParams = BuildSurfaceFlowParams(b, dtSeconds, (uint)substeps);
        vk.BufferUpdate(
            b.BufSurfaceFlowParams!,
            0UL,
            MemoryMarshal.AsBytes(MemoryMarshal.CreateReadOnlySpan(ref surfaceParams, 1)));

        ReadOnlySpan<uint> ctrlTail = stackalloc uint[]
        {
            0u,                   // @136 DeepestBits
            0u,                   // @140 NewPeak
            (uint)substeps,       // @144 Ticks
            0u,                   // @148 TickOffset
            b.BedEpoch,           // @152 BedEpoch
            0u,                   // @156 BedRequests
            0u,                   // @160 ErodibleHalfMeterParents
            0u,                   // @164 BedSlotsUsed
            0u,                   // @168 OverflowFlags
            0u,                   // @172 DryFrontierHits
        };
        vk.BufferUpdate(b.BufAdaptiveCtrl!, 136UL, MemoryMarshal.AsBytes(ctrlTail));

        GpuAdaptiveControl ctrl = InitializeRoutingWindow(
            b,
            firstWindow,
            substeps,
            activeTileCount,
            surfaceParams.MaxLevel,
            pacer);
        int totalHostTicks = checked((int)(ctrl.Ticks - ctrl.TickOffset));
        if (ctrl.ActiveCells == 0u)
        {
            pacer.Skip(totalHostTicks);
            return Math.Max(1, checked((int)(ctrl.Ticks / (uint)substeps)));
        }

        uint knownTicks = ctrl.Ticks;
        uint activeW0Parents = ctrl.LevelCounts[0] / 16u;
        uint erodibleW0Parents = ctrl.ErodibleHalfMeterParents;
        int knownBedUsed = (int)ctrl.BedSlotsUsed;

        // One parent spans four finest cells. Inspect the moving front at
        // this fixed tick interval, independent of remote wet-cell counts.
        const int checkPeriod = 4;
        int executed = 0;
        while (executed < totalHostTicks)
        {
            int blockTicks = Math.Min(totalHostTicks - executed, checkPeriod);
            ExecuteHydraulicSubstepBlock(
                b,
                executed,
                blockTicks,
                totalHostTicks,
                activeW0Parents,
                erodibleW0Parents,
                ref knownBedUsed,
                pacer,
                out bool listOpen);

            executed += blockTicks;

            // Check wave refinement and reclassify the active reach in one submission.
            bool evalFused = false;
            if (executed < totalHostTicks)
            {
                if (!listOpen)
                {
                    vk.ComputeListBegin();
                    listOpen = true;
                }
                var clockPush = new SurfaceUtilPush { TickIndex = (uint)executed, SyncFlags = 0u };
                vk.BindPipeline(_pipelineSurfaceUtils[(int)SurfaceUtilPhase.WaveClockPrep]!);
                vk.BindDescriptorSet(b.SurfaceFlowDescriptor(b.ActiveBank, b.CurrBuf));
                vk.PushConstants(MemoryMarshal.AsBytes(MemoryMarshal.CreateReadOnlySpan(ref clockPush, 1)));
                vk.Dispatch(1u, 1u, 1u);
                vk.ComputeListAddBarrier();

                RecordReclassifyEval(
                    b,
                    initMode: false,
                    firstWindow: false,
                    currentTick: (uint)executed,
                    maxLevel: surfaceParams.MaxLevel);
                ctrl = SubmitAndReadAdaptiveControl(b);
                listOpen = false;
                evalFused = true;
            }
            else
            {
                ctrl = listOpen ? SubmitAndReadAdaptiveControl(b) : ReadAdaptiveControl(b);
                listOpen = false;
            }
            pacer.EndBlockSynced();
            CheckAdaptiveOverflow(in ctrl);

            bool dtRefined = false;
            if (ctrl.Ticks > knownTicks)
            {
                knownTicks = ctrl.Ticks;
                int newTotal = checked((int)(ctrl.Ticks - ctrl.TickOffset));
                if (newTotal > totalHostTicks)
                {
                    pacer.Extend(newTotal - totalHostTicks);
                    totalHostTicks = newTotal;
                }
                dtRefined = true;
            }

            knownBedUsed = (int)ctrl.BedSlotsUsed;
            if (executed >= totalHostTicks)
                break;

            if (EvaluateAndRebuildMidWindow(
                b,
                executed,
                surfaceParams.MaxLevel,
                evalFused,
                dtRefined,
                ref ctrl,
                ref activeW0Parents,
                ref erodibleW0Parents,
                ref knownBedUsed))
            {
                // AllocateCells already flushed every retiring parent back to BufDyn[CurrBuf].
                pacer.Skip(totalHostTicks - executed);
                break;
            }
        }

        // End-of-window sync back to BufDyn[CurrBuf] & race-free dry retirement (if any cells remain active).
        if (Volatile.Read(ref b.ActiveCellsCount) > 0)
        {
            vk.ComputeListBegin();
            RecordSyncToDyn(b, (uint)executed);
            if (recordOutletCredit)
            {
                var creditPush = default(SurfaceUtilPush);
                vk.BindPipeline(_pipelineSurfaceUtils[(int)SurfaceUtilPhase.OutletCredit]!);
                vk.BindDescriptorSet(b.SurfaceFlowDescriptor(b.ActiveBank, b.CurrBuf));
                vk.PushConstants(MemoryMarshal.AsBytes(MemoryMarshal.CreateReadOnlySpan(ref creditPush, 1)));
                Dispatch1D((uint)b.Descriptor.OutletFaces.Count);
                vk.ComputeListAddBarrier();
                outletCredited = true;
            }
            ctrl = SubmitAndReadAdaptiveControl(b);
            CheckAdaptiveOverflow(in ctrl);
            Volatile.Write(ref b.ActiveCellsCount, ctrl.ActiveParents == 0u ? 0 : (int)ctrl.ActiveCells);
        }

        b.BedEpoch = ctrl.BedEpoch;
        LastHydraulicSteps += executed;
        int clockFactor = checked((int)(ctrl.Ticks / (uint)substeps));
        return Math.Max(1, clockFactor);
    }
}
