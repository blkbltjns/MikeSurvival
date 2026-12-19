using System;
using System.Collections.Generic;
using System.Runtime.InteropServices;
using System.Threading;
using MikeSurvival.Model;
using GpuBuffer = MikeSurvival.GpuCompute.VulkanComputeDevice.GpuBuffer;

namespace MikeSurvival.GpuCompute;

public sealed partial class GpuStageBCompute
{
    private sealed class SolveReadbackPayload
    {
        public required float[] InitialSurface { get; init; }
        public required float[] Bed { get; init; }
        public required float[] Regolith { get; init; }
        public required float[] Grain { get; init; }
        public required float[] Erodibility { get; init; }
        public required float[] RockWeakness { get; init; }
        public required float[] Discharge { get; init; }
        public required uint[] Flags { get; init; }
        public required List<byte[]> ColumnPages { get; init; }
        public required RockHistory History { get; init; }
        public required StageBOutletResult[] Outlets { get; init; }
        public required DischargeM3PerSec GeologicOutflowM3PerSec { get; init; }
        public required Meter MaxFluvialUndershootMeters { get; init; }
        public required BankExchangeDiagnostics BankExchange { get; init; }
        public required long PeakAllocatedVramBytes { get; init; }
    }

    // Encapsulates all live GPU state and dispatch helpers for one sub-basin solve on _gpuThread.
    private sealed class StageBSolveContext
    {
        private readonly VulkanComputeDevice _vk;
        private readonly VulkanComputeDevice.GpuComputePipeline _stepPipeline;
        private readonly VulkanComputeDevice.GpuComputePipeline _creepPipeline;
        private readonly SolvePacer _pacer;
        private readonly ClastCapture _clasts;
        private readonly Func<ulong, GpuBuffer> _allocateBuffer;
        private readonly Action<GpuBuffer> _release;
        private readonly Func<string, Exception> _descriptorLimitError;

        private readonly GpuBuffer _permanent;
        private readonly GpuBuffer _flags;
        private readonly GpuBuffer _counters;
        private readonly GpuBuffer _uniforms;
        private readonly GpuBuffer _directory;
        private readonly GpuBuffer _dirtyA;
        private readonly GpuBuffer _dirtyB;
        private readonly GpuBuffer _temporary;
        private readonly GpuBuffer _tileLists;

        private readonly ulong _tileBytes;
        private readonly ulong _indirectOffsetBytes;
        private readonly uint _inBasinGridX;
        private readonly uint _inBasinGridY;

        private GpuBuffer _columns;
        private VulkanComputeDevice.GpuDescriptorSet? _stepSet;
        private VulkanComputeDevice.GpuComputePipeline? _activePipeline;
        private bool _firstInBatch = true;

        public StageBSubBasinInput Input { get; }
        public ulong UsedColumnBytes { get; private set; }
        public GpuBuffer ColumnsBuffer => _columns;
        public VulkanComputeDevice.GpuDescriptorSet? StepDescriptorSet => _stepSet;
        public bool HasColumns => UsedColumnBytes != 0UL;
        public bool IsCancelled => _pacer.Cancelled;

        public StageBSolveContext(
            StageBSubBasinInput input,
            VulkanComputeDevice vk,
            VulkanComputeDevice.GpuComputePipeline stepPipeline,
            VulkanComputeDevice.GpuComputePipeline creepPipeline,
            SolvePacer pacer,
            ClastCapture clasts,
            Func<ulong, GpuBuffer> allocateBuffer,
            Action<GpuBuffer> release,
            Func<string, Exception> descriptorLimitError,
            GpuBuffer permanent,
            GpuBuffer flags,
            GpuBuffer counters,
            GpuBuffer uniforms,
            GpuBuffer directory,
            GpuBuffer dirtyA,
            GpuBuffer dirtyB,
            GpuBuffer columns,
            GpuBuffer temporary,
            GpuBuffer tileLists,
            ulong tileBytes,
            ulong indirectOffsetBytes,
            uint inBasinGridX,
            uint inBasinGridY)
        {
            Input = input;
            _vk = vk;
            _stepPipeline = stepPipeline;
            _creepPipeline = creepPipeline;
            _pacer = pacer;
            _clasts = clasts;
            _allocateBuffer = allocateBuffer;
            _release = release;
            _descriptorLimitError = descriptorLimitError;
            _permanent = permanent;
            _flags = flags;
            _counters = counters;
            _uniforms = uniforms;
            _directory = directory;
            _dirtyA = dirtyA;
            _dirtyB = dirtyB;
            _columns = columns;
            _temporary = temporary;
            _tileLists = tileLists;
            _tileBytes = tileBytes;
            _indirectOffsetBytes = indirectOffsetBytes;
            _inBasinGridX = inBasinGridX;
            _inBasinGridY = inBasinGridY;
            BindStepDescriptorSet();
        }

        public void ReleaseStepDescriptorSet()
        {
            if (_stepSet is null)
                return;
            _vk.FreeDescriptorSet(_stepSet);
            _stepSet = null;
        }

        private void BindStepDescriptorSet()
        {
            _stepSet = _vk.CreateDescriptorSet(
                _stepPipeline,
                _permanent,
                _flags,
                _counters,
                _uniforms,
                _directory,
                _dirtyA,
                _dirtyB,
                _columns,
                _clasts.Buffer,
                _temporary,
                _tileLists);
        }

        public void BeginBatch(StageBPacingPhase phase)
        {
            _vk.ComputeListBegin();
            _pacer.BeginBatch(phase);
            _activePipeline = null;
            _firstInBatch = true;
        }

        public void EndBatch(bool splitByBudget)
        {
            _vk.ComputeListEnd();
            _vk.SubmitAndSync();
            _pacer.CompleteBatch(splitByBudget);
        }

        private void UsePipeline(VulkanComputeDevice.GpuComputePipeline pipeline)
        {
            if (ReferenceEquals(_activePipeline, pipeline))
                return;
            _vk.BindPipeline(pipeline);
            _vk.BindDescriptorSet(_stepSet!);
            _activePipeline = pipeline;
        }

        public void DispatchInBasin(StageBPass pass, uint ping = 0u, uint option = 0u)
        {
            if (_pacer.Cancelled || _inBasinGridX == 0u || _inBasinGridY == 0u)
                return;
            if (!_firstInBatch)
                _vk.ComputeListAddBarrier();
            _firstInBatch = false;
            UsePipeline(_stepPipeline);
            PushStepConstants(_vk, (uint)pass, ping, option);
            _vk.Dispatch(_inBasinGridX, _inBasinGridY, 1u);
        }

        public void DispatchCreep(uint ping, uint option)
        {
            if (_pacer.Cancelled)
                return;
            if (_pacer.ShouldSplitBatch())
            {
                EndBatch(splitByBudget: true);
                if (_pacer.Cancelled)
                    return;
                BeginBatch(StageBPacingPhase.Creep);
            }

            uint chunks = (uint)(UsedColumnBytes / StageBLayout.ColumnChunkBytes);
            if (ping is >= (uint)StageBCreepPass.InteriorMin and < StageBLayout.CreepInteriorMax)
            {
                var gridSize = CreepInteriorGrid(chunks);
                if (gridSize.X == 0u || gridSize.Y == 0u)
                    return;
                if (!_firstInBatch)
                    _vk.ComputeListAddBarrier();
                _firstInBatch = false;
                UsePipeline(_creepPipeline);
                PushStepConstants(_vk, chunks, ping, option);
                _vk.Dispatch(gridSize.X, gridSize.Y, 1u);
                return;
            }

            if (_inBasinGridX == 0u || _inBasinGridY == 0u)
                return;
            if (!_firstInBatch)
                _vk.ComputeListAddBarrier();
            _firstInBatch = false;
            UsePipeline(_creepPipeline);
            PushStepConstants(_vk, chunks, ping, option);
            _vk.Dispatch(_inBasinGridX, _inBasinGridY, 1u);
        }

        public uint CaptureClastPassAAndReadChunkCount(int step)
        {
            ulong allocatedChunkCounterOffsetBytes = (ulong)StageBStatIndex.AllocatedColumnChunks * sizeof(uint);
            return _clasts.RecordPassA(
                step,
                replayJournalPass: () =>
                {
                    BeginBatch(StageBPacingPhase.RiverSweep);
                    DispatchInBasin(StageBPass.ClastJournal);
                },
                isCancelled: () => _pacer.Cancelled,
                pairBuffer: _counters,
                pairOffsetBytes: allocatedChunkCounterOffsetBytes,
                onBatchSync: () => _pacer.CompleteBatch(splitByBudget: false));
        }

        public void PrepareClastPassB() => _clasts.PrepareFluvialPlucking();

        public void CaptureClastPassB(int step)
        {
            _clasts.RecordPassB(
                step,
                replayJournalPass: () =>
                {
                    BeginBatch(StageBPacingPhase.RiverSweep);
                    DispatchInBasin(StageBPass.ClastJournal);
                },
                isCancelled: () => _pacer.Cancelled,
                onBatchSync: () => _pacer.CompleteBatch(splitByBudget: false));
        }

        public void LaunchClastHistoryAdvance(int step) => _clasts.LaunchAdvance(step, _permanent);

        public void PrepareNextClastStep(int nextStep) => _clasts.PrepareNext(nextStep);

        public void ResizeColumns(uint usedChunks)
        {
            if (_pacer.Cancelled)
                return;

            ulong previousUsedBytes = UsedColumnBytes;
            UsedColumnBytes = usedChunks * StageBLayout.ColumnChunkBytes;
            if (UsedColumnBytes <= _columns.VirtualSizeBytes)
                return;

            var basin = Input.Basin;
            ulong maxPhysicalBytes = (ulong)basin.InBasinCellCount * 1024UL;
            ulong deviceLimitBytes = Math.Min(maxPhysicalBytes, _vk.MaxStorageBufferRangeBytes & ~255u);
            if (UsedColumnBytes > maxPhysicalBytes)
                throw new InvalidOperationException($"Refined column storage exceeds physical limit for {basin.InBasinCellCount} cells.");
            if (UsedColumnBytes > deviceLimitBytes)
                throw _descriptorLimitError($"Refined columns require {UsedColumnBytes} bytes, exceeding device limit ({deviceLimitBytes} bytes).");

            if (!_pacer.WaitForCheckpoint())
                return;

            ulong nextSizeBytes = Math.Min(
                deviceLimitBytes,
                Math.Max(_columns.VirtualSizeBytes * 2UL, (UsedColumnBytes + UsedColumnBytes / 4UL + 255UL) & ~255UL));
            GpuBuffer oldColumns = _columns;
            GpuBuffer nextColumns = _allocateBuffer(nextSizeBytes);
            if (previousUsedBytes > 0UL)
                _vk.BufferCopy(oldColumns, nextColumns, 0UL, 0UL, previousUsedBytes);
            _vk.BufferClear(nextColumns, previousUsedBytes, nextSizeBytes - previousUsedBytes);
            _vk.SubmitAndSync();

            ReleaseStepDescriptorSet();
            _columns = nextColumns;
            _release(oldColumns);
            BindStepDescriptorSet();
        }

        public void RunSweep(StageBPass initPass, StageBPass sweepPass, bool refreshSurface)
        {
            if (_pacer.Cancelled)
                return;

            // An even batch returns the active values to the primary ping-pong plane.
            // A strictly descending path cannot revisit an owned cell.
            const int batchPasses = 32;
            Span<byte> changeCountBytes = stackalloc byte[4];
            _vk.BufferClear(_dirtyA, 0UL, _tileBytes);
            _vk.BufferClear(_dirtyB, 0UL, _tileBytes);
            _vk.BufferClear(_counters, (ulong)(StageBLayout.BoundaryCommandWord + 3) * sizeof(uint), 8UL);

            for (long iterations = 0; iterations <= Input.Basin.InBasinCellCount + batchPasses; iterations += batchPasses)
            {
                _vk.BufferClear(_counters, 0UL, 8UL);
                BeginBatch(StageBPacingPhase.RiverSweep);
                UsePipeline(_stepPipeline);
                if (iterations == 0)
                    DispatchInBasin(initPass, 0u, refreshSurface ? 1u : 0u);

                for (uint pass = 0u; pass < batchPasses; ++pass)
                {
                    if (_pacer.ShouldSplitBatch())
                    {
                        EndBatch(splitByBudget: true);
                        if (_pacer.Cancelled)
                            return;
                        BeginBatch(StageBPacingPhase.RiverSweep);
                        UsePipeline(_stepPipeline);
                    }
                    if (!_firstInBatch)
                        _vk.ComputeListAddBarrier(afterIndirect: pass > 0u);
                    _firstInBatch = false;
                    PushStepConstants(_vk, (uint)StageBPass.PrepareSweep, pass & 1u, 0u);
                    _vk.Dispatch(1u, 1u, 1u);
                    _vk.ComputeListAddBarrier();
                    PushStepConstants(_vk, (uint)sweepPass, pass & 1u, pass == batchPasses - 1u ? 1u : 0u);
                    _vk.DispatchIndirect(_counters, _indirectOffsetBytes);
                }

                _vk.SubmitAndReadBuffer(_counters, 0UL, changeCountBytes);
                if (!_pacer.CompleteBatch(splitByBudget: false))
                    return;
                if (BitConverter.ToUInt32(changeCountBytes) == 0u)
                    return;
            }

            throw new InvalidOperationException($"Stage B river sweep '{sweepPass}' did not converge within the basin cell bound.");
        }

        public void RelaxGravity()
        {
            if (_pacer.Cancelled)
                return;

            _vk.BufferClear(_counters, 0UL, 8UL);
            BeginBatch(StageBPacingPhase.GravityRelax);
            // Distribute sediment deposited by settle() uniformly across sub-cell columns before
            // frictional bank relaxation (option = 0 skips conservation-drift error logging).
            if (HasColumns)
                DispatchInBasin(StageBPass.ReconcileColumns, ping: 0u, option: 0u);
            DispatchInBasin(StageBPass.GravityInit);
            EndBatch(splitByBudget: false);
            if (_pacer.Cancelled)
                return;

            // Global L3-coordinate parity ((originL3 & 1)) aligns face colors across L3 seams
            // because StageBL3Container.SideL0 == 27 is odd (asserted in StageBLayout).
            // Each 32-epoch batch returns the live active list to slot 0.
            var basin = Input.Basin;
            Span<byte> remainingCountBytes = stackalloc byte[4];
            uint remaining = (uint)basin.InBasinCellCount;
            ulong maxEpochs = Math.Max(4096UL, (ulong)basin.InBasinCellCount * 2UL + 1024UL);
            ulong epoch = 1UL;

            while (remaining != 0u)
            {
                if (epoch > maxEpochs)
                {
                    throw new InvalidOperationException(
                        $"Stage B gravity relaxation did not converge after {maxEpochs} epochs ({remaining} active cells remaining).");
                }

                BeginBatch(StageBPacingPhase.GravityRelax);
                UsePipeline(_stepPipeline);

                void SweepIndirect(uint color, uint epochWord)
                {
                    _vk.ComputeListAddBarrier();
                    PushStepConstants(_vk, (uint)StageBPass.GravityRelax, color, epochWord);
                    _vk.DispatchIndirect(_counters, _indirectOffsetBytes);
                }

                for (int i = 0; i < 32; i++, epoch++)
                {
                    if (_pacer.ShouldSplitBatch())
                    {
                        EndBatch(splitByBudget: true);
                        if (_pacer.Cancelled)
                            return;
                        BeginBatch(StageBPacingPhase.GravityRelax);
                        UsePipeline(_stepPipeline);
                    }
                    if (!_firstInBatch)
                        _vk.ComputeListAddBarrier(afterIndirect: true);
                    _firstInBatch = false;

                    uint epochWord = checked((uint)epoch);
                    PushStepConstants(_vk, (uint)StageBPass.PrepareGravity, 0u, epochWord);
                    _vk.Dispatch(1u, 1u, 1u);
                    for (int phase = 0; phase < 4; phase++)
                    {
                        int face = (phase + (int)epochWord - 1) & 3;
                        long origin = face < 2 ? basin.OriginL3Ix : basin.OriginL3Iz;
                        SweepIndirect((uint)(face ^ (int)(origin & 1L)), epochWord);
                    }
                    if (HasColumns)
                        SweepIndirect(4u, epochWord);
                }

                _vk.SubmitAndReadBuffer(_counters, 0UL, remainingCountBytes);
                if (!_pacer.CompleteBatch(splitByBudget: false))
                    return;
                remaining = BitConverter.ToUInt32(remainingCountBytes);
            }
        }
    }

    // Runs exclusively on _gpuThread, releasing all Vulkan resources and background workspace
    // leases before returning readback arrays so CPU publication runs off the GPU thread.
    private SolveReadbackPayload? RunGpuEvolutionOnWorker(
        StageBSubBasinInput input,
        PackedGrid grid,
        double baseElevLocalMeters,
        double valleyDatumAslMeters,
        uint[] prepConfig,
        float[] surveyGrid,
        float[] lithologySegments,
        GpuStepParams stepParams)
    {
        VulkanComputeDevice vk = _vk!;
        vk.Background = false;
        using var backgroundLease = new BackgroundJobLease(_budget);
        var pacer = new SolvePacer(vk, _budget, input.BackgroundMode, () => Volatile.Read(ref _disposed) != 0, backgroundLease);

        try
        {
            if (!pacer.WaitForCheckpoint())
                return null;

            uint inBasinCount = (uint)grid.InBasinTiles.Length;
            if (inBasinCount == 0u)
                throw new InvalidOperationException("Stage B sub-basin has no in-basin tiles to evolve.");

            UnifiedSubBasinDescriptor basin = input.Basin;
            uint tilesX = (uint)grid.TilesX;
            uint tilesZ = (uint)grid.TilesZ;
            ulong planeBytes = (ulong)grid.Count * sizeof(float);
            ulong tileBytes = (ulong)grid.Directory.Length * sizeof(uint);
            ulong bankBytes = (ulong)StageBLayout.PlanesPerBank * planeBytes;

            Exception DescriptorLimitError(string message) => vk.Background
                ? new StageBDeferredException(message, deviceLimit: true)
                : new InvalidOperationException(message);

            if (bankBytes > vk.MaxStorageBufferRangeBytes)
            {
                throw DescriptorLimitError(
                    $"One packed Stage B field bank requires {bankBytes} bytes, exceeding GPU storage buffer range ({vk.MaxStorageBufferRangeBytes} bytes).");
            }

            if (vk.Background)
                vk.CheckBackgroundMemoryAdmission(InitialWorkspaceBytes(grid, prepConfig.Length, surveyGrid.Length, lithologySegments.Length));

            var allocations = new List<GpuBuffer>();
            long liveBytes = 0L;
            long peakAllocatedVramBytes = 0L;

            GpuBuffer AllocateBuffer(ulong sizeBytes, ReadOnlySpan<byte> initialData, bool indirect)
            {
                if (sizeBytes > vk.MaxStorageBufferRangeBytes)
                    throw DescriptorLimitError($"Stage B buffer ({sizeBytes} bytes) exceeds GPU storage buffer range ({vk.MaxStorageBufferRangeBytes} bytes).");
                GpuBuffer buffer = vk.CreateStorageBuffer(sizeBytes, initialData, indirect: indirect);
                allocations.Add(buffer);
                liveBytes += (long)buffer.CommittedBytes;
                if (liveBytes > peakAllocatedVramBytes)
                    peakAllocatedVramBytes = liveBytes;
                return buffer;
            }

            GpuBuffer UploadArray<T>(T[] values, bool indirect = false) where T : unmanaged
            {
                ReadOnlySpan<byte> bytes = MemoryMarshal.AsBytes(values.AsSpan());
                return AllocateBuffer((ulong)bytes.Length, bytes, indirect);
            }

            void ReleaseBuffer(GpuBuffer buffer)
            {
                allocations.Remove(buffer);
                liveBytes -= (long)buffer.CommittedBytes;
                vk.FreeBuffer(buffer);
            }

            void ReadInto<T>(GpuBuffer buffer, ulong offsetBytes, T[] target) where T : unmanaged
            {
                if (pacer.Cancelled)
                    return;
                vk.BufferGetData(buffer, offsetBytes, MemoryMarshal.AsBytes(target.AsSpan()));
                pacer.WaitForCheckpoint();
            }

            float[] ReadPlane(GpuBuffer buffer, int fieldIndex)
            {
                var values = new float[grid.Count];
                ReadInto(buffer, (ulong)fieldIndex * planeBytes, values);
                return values;
            }

            List<byte[]> ReadColumns(GpuBuffer buffer, ulong usedBytes)
            {
                var pages = new List<byte[]>();
                for (ulong offsetBytes = 0UL; offsetBytes < usedBytes; offsetBytes += (ulong)StageBLayout.ColumnPageBytes)
                {
                    if (pacer.Cancelled)
                        break;
                    ulong chunkBytes = Math.Min((ulong)StageBLayout.ColumnPageBytes, usedBytes - offsetBytes);
                    pages.Add(vk.BufferGetData(buffer, offsetBytes, chunkBytes));
                    if (!pacer.WaitForCheckpoint())
                        break;
                }
                return pages;
            }

            int statWords = StageBLayout.BoundaryWords(basin.OutletFaces.Count);
            if ((ulong)statWords * sizeof(uint) > vk.MaxStorageBufferRangeBytes)
                throw DescriptorLimitError("Stage B boundary statistics ledger exceeds GPU storage buffer range.");

            var stats = new uint[statWords];
            stats[StageBStatIndex.ErosionSteps] = StageBLayout.ErosionSteps;
            ulong indirectOffsetBytes = (ulong)StageBLayout.BoundaryCommandWord * sizeof(uint);
            uint inBasinGridY = (inBasinCount + StageBLayout.MaxWorkgroupsPerAxis - 1u) / StageBLayout.MaxWorkgroupsPerAxis;
            uint inBasinGridX = (inBasinCount + inBasinGridY - 1u) / inBasinGridY;

            VulkanComputeDevice.GpuDescriptorSet? prepareSet = null;
            StageBSolveContext? solveContext = null;

            // Single-owner lifetime for the clast journal buffer and its worker task.
            using var clasts = new ClastCapture(vk, input, grid.Count, baseElevLocalMeters, grid.IsOwned, grid.Pack);
            liveBytes = (long)clasts.Buffer.CommittedBytes;
            peakAllocatedVramBytes = liveBytes;

            try
            {
                GpuBuffer permanent = AllocateBuffer(bankBytes, ReadOnlySpan<byte>.Empty, false);
                GpuBuffer flags = AllocateBuffer((ulong)StageBLayout.UintFields * planeBytes, ReadOnlySpan<byte>.Empty, false);
                GpuBuffer directory = UploadArray(grid.Directory);
                GpuBuffer cfgBuffer = UploadArray(prepConfig);
                GpuBuffer surveyBuffer = UploadArray(surveyGrid);
                GpuBuffer segmentBuffer = UploadArray(lithologySegments);

                vk.BufferClear(permanent, 0UL, bankBytes);
                vk.BufferClear(flags, 0UL, (ulong)StageBLayout.UintFields * planeBytes);
                vk.BufferUpdate(flags, 0UL, MemoryMarshal.AsBytes(grid.Flags.AsSpan()));

                prepareSet = vk.CreateDescriptorSet(_plPrep!, permanent, flags, cfgBuffer, surveyBuffer, segmentBuffer, directory);
                vk.ComputeListBegin();
                vk.BindPipeline(_plPrep!);
                vk.BindDescriptorSet(prepareSet);
                vk.Dispatch(tilesX, tilesZ, 1u);
                vk.ComputeListEnd();
                vk.SubmitAndSync();
                vk.FreeDescriptorSet(prepareSet);
                prepareSet = null;

                ReleaseBuffer(cfgBuffer);
                ReleaseBuffer(surveyBuffer);
                ReleaseBuffer(segmentBuffer);

                float[] initialSurface = ReadPlane(permanent, StageBLayout.FieldSurfaceMeters);
                if (pacer.Cancelled || !pacer.WaitForCheckpoint())
                    return null;

                PrepareBoundary(grid, initialSurface, valleyDatumAslMeters, baseElevLocalMeters, stats, ref stepParams);
                stepParams.InBasinTileCount = inBasinCount;

                // Allocate phase-2 simulation buffers only after confirming the job is still active.
                GpuBuffer uniforms = UploadArray([stepParams]);
                GpuBuffer counters = UploadArray(stats, indirect: true);
                GpuBuffer dirtyA = AllocateBuffer(tileBytes, ReadOnlySpan<byte>.Empty, false);
                GpuBuffer dirtyB = AllocateBuffer(tileBytes, ReadOnlySpan<byte>.Empty, false);
                GpuBuffer temporary = AllocateBuffer(bankBytes, ReadOnlySpan<byte>.Empty, false);
                ulong activeListBytes = (ulong)grid.Directory.Length * 2UL * sizeof(uint);
                ulong inBasinListBytes = (ulong)grid.InBasinTiles.Length * sizeof(uint);
                GpuBuffer tileLists = AllocateBuffer(activeListBytes + inBasinListBytes, ReadOnlySpan<byte>.Empty, false);

                vk.BufferClear(dirtyA, 0UL, tileBytes);
                vk.BufferClear(dirtyB, 0UL, tileBytes);
                vk.BufferClear(temporary, 0UL, bankBytes);
                vk.BufferClear(tileLists, 0UL, activeListBytes);
                vk.BufferUpdate(tileLists, activeListBytes, MemoryMarshal.AsBytes(grid.InBasinTiles.AsSpan()));

                ulong initialColumnBytes = Math.Max(StageBLayout.ColumnChunkBytes, Math.Min(16UL << 20, ((ulong)grid.Count * 4UL) & ~255UL));
                GpuBuffer columns = AllocateBuffer(initialColumnBytes, ReadOnlySpan<byte>.Empty, false);
                vk.BufferClear(columns, 0UL, initialColumnBytes);

                solveContext = new StageBSolveContext(
                    input,
                    vk,
                    _plStep!,
                    _plCreep!,
                    pacer,
                    clasts,
                    sizeBytes => AllocateBuffer(sizeBytes, ReadOnlySpan<byte>.Empty, false),
                    ReleaseBuffer,
                    DescriptorLimitError,
                    permanent,
                    flags,
                    counters,
                    uniforms,
                    directory,
                    dirtyA,
                    dirtyB,
                    columns,
                    temporary,
                    tileLists,
                    tileBytes,
                    indirectOffsetBytes,
                    inBasinGridX,
                    inBasinGridY);

                SolveEpochs(solveContext);
                if (pacer.Cancelled)
                    return null;

                ReadInto(counters, 0UL, stats);
                if (pacer.Cancelled)
                    return null;
                if (stats[StageBStatIndex.NegativeStoreFlags] != 0u)
                    throw new InvalidOperationException("Negative regolith depth encountered during bank relaxation.");

                float ReadStatFloat(int index) => BitConverter.UInt32BitsToSingle(stats[index]);
                var (outlets, geologicOutflowM3PerSec) = ReadBoundary(grid, stats, stepParams.BaseQ);
                Meter maxFluvialUndershootMeters = Meter.Create(ReadStatFloat(StageBStatIndex.MaxFluvialUndershoot));
                var bankExchange = new BankExchangeDiagnostics(
                    stats[StageBStatIndex.CoarsePairTransfers],
                    stats[StageBStatIndex.CoarseInterfaceTransfers],
                    stats[StageBStatIndex.EqualResolutionTransfers],
                    stats[StageBStatIndex.MixedResolutionTransfers],
                    ReadStatFloat(StageBStatIndex.MaxVolumeErrorM3),
                    ReadStatFloat(StageBStatIndex.MaxParentErrorMeters));

                RockHistory history = clasts.Complete();
                solveContext.ReleaseStepDescriptorSet();
                ReleaseBuffer(temporary);

                ReadInto(flags, 0UL, grid.Flags);
                if (pacer.Cancelled)
                    return null;
                ReleaseBuffer(flags);

                List<byte[]> columnPages = ReadColumns(solveContext.ColumnsBuffer, solveContext.UsedColumnBytes);
                if (pacer.Cancelled)
                    return null;
                ReleaseBuffer(solveContext.ColumnsBuffer);

                float[] bed = ReadPlane(permanent, StageBLayout.FieldBedrockMeters);
                float[] regolith = ReadPlane(permanent, StageBLayout.FieldRegolithDepthMeters);
                float[] grain = ReadPlane(permanent, StageBLayout.FieldGrainD50Meters);
                float[] erodibility = ReadPlane(permanent, StageBLayout.FieldBedrockErodibility);
                float[] rockWeakness = ReadPlane(permanent, StageBLayout.FieldRockWeakness);
                float[] discharge = ReadPlane(permanent, StageBLayout.FieldDischargeM3PerSec);
                if (pacer.Cancelled)
                    return null;

                return new SolveReadbackPayload
                {
                    InitialSurface = initialSurface,
                    Bed = bed,
                    Regolith = regolith,
                    Grain = grain,
                    Erodibility = erodibility,
                    RockWeakness = rockWeakness,
                    Discharge = discharge,
                    Flags = grid.Flags,
                    ColumnPages = columnPages,
                    History = history,
                    Outlets = outlets,
                    GeologicOutflowM3PerSec = geologicOutflowM3PerSec,
                    MaxFluvialUndershootMeters = maxFluvialUndershootMeters,
                    BankExchange = bankExchange,
                    PeakAllocatedVramBytes = peakAllocatedVramBytes,
                };
            }
            finally
            {
                solveContext?.ReleaseStepDescriptorSet();
                vk.FreeDescriptorSet(prepareSet);
                foreach (GpuBuffer resource in allocations)
                    vk.FreeBuffer(resource);
                // Note: clasts.Dispose() runs right after this inner finally, and backgroundLease.Dispose()
                // runs after the outer finally, so all GPU allocations are freed BEFORE notifying any
                // waiting foreground memory request.
            }
        }
        finally
        {
            vk.Background = false;
        }
    }
}
