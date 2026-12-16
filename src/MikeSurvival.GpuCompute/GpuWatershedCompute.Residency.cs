using System;
using System.Runtime.InteropServices;

namespace MikeSurvival.GpuCompute;

public sealed partial class GpuWatershedCompute
{
    private const ulong AmrCellBytes = 64UL;
    private const ulong AmrFluxAccumBytes = 4UL;
    private const ulong AmrParentWorkBytes = 32UL;
    private const ulong AmrParentClassBytes = 16UL;
    private const ulong AmrBedStampBytes = 8UL;
    private const ulong AmrControlBytes = 512UL;
    private const ulong AmrReclassControlBytes = 112UL;
    private const long MaxDirCellId = 0x03ffffffL; // 26-bit 1-based baseId in BufDir (67,108,863 cells)
    private const long DenseCellBytes = 2L * (long)AmrCellBytes + 2L * (long)AmrFluxAccumBytes + 4L;

    internal bool ExerciseSparseStorage { get; init; }
    internal bool SupportsSparseStorage => _vk!.SupportsResidency;
    internal int CommittedWetSlots => _primaryBasin?.CommittedCells ?? 0;
    internal int CommittedBedSlots => _primaryBasin?.CommittedBed ?? 0;
    internal int ActiveCellsCount => _primaryBasin?.ActiveCellsCount ?? 0;

    internal unsafe (uint[] Levels, uint[] Clocks, uint ActiveParents, uint ActiveCells) ReadAdaptiveStats()
    {
        return RunOnGpuThread(() =>
        {
            var b = EnsurePrimaryBasinOnWorker();
            var ctrl = ReadAmrControl(b);
            var levels = new uint[6];
            var clocks = new uint[5];
            for (int i = 0; i < 6; i++) levels[i] = ctrl.LevelCounts[i];
            for (int i = 0; i < 5; i++) clocks[i] = ctrl.ClockCounts[i];
            return (levels, clocks, ctrl.ActiveParents, ctrl.ActiveCells);
        });
    }

    internal unsafe (uint ErodibleL0Parents, uint BedSlotsUsed, int CommittedBed, uint ActiveTiles, double MouthOutflowM3) ReadAdaptiveDiagnostics()
    {
        return RunOnGpuThread(() =>
        {
            var b = EnsurePrimaryBasinOnWorker();
            var ctrl = ReadAmrControl(b);
            uint[] ind = FromBytes<uint>(_vk!.BufferGetData(b.BufIndirectTile!, 0UL, 16UL));
            uint activeTiles = ind.Length >= 4 ? ind[3] : 0u;
            double mouthVol = 0.0;
            int outCount = b.Descriptor.OutflowCells.Length;
            if (outCount > 0)
            {
                uint[] raw = FromBytes<uint>(_vk.BufferGetData(b.BufMouthOutflow!, 0UL, (ulong)(OutletWords * outCount * 4)));
                for (int f = 0; f < outCount; f++)
                    mouthVol += BitConverter.UInt32BitsToSingle(raw[OutletWords * f + 1]);
            }
            return (ctrl.ErodibleL0Parents, ctrl.BedSlotsUsed, b.CommittedBed, activeTiles, mouthVol);
        });
    }

    private VulkanComputeDevice.GpuBuffer WorkBuffer(ResidentSubBasin b, ulong size)
        => b.Sparse ? _vk!.Reserve(Math.Max(size, 16UL)) : _vk!.CreateStorageBuffer(Math.Max(size, 16UL));

    private static unsafe void VerifyAmrStructSizes()
    {
        if (sizeof(GpuAmrCell) != (int)AmrCellBytes)
            throw new InvalidOperationException($"GpuAmrCell size mismatch: {sizeof(GpuAmrCell)} != {AmrCellBytes}");
        if (sizeof(GpuParentWork) != (int)AmrParentWorkBytes)
            throw new InvalidOperationException($"GpuParentWork size mismatch: {sizeof(GpuParentWork)} != {AmrParentWorkBytes}");
        if (sizeof(GpuParentClass) != (int)AmrParentClassBytes)
            throw new InvalidOperationException($"GpuParentClass size mismatch: {sizeof(GpuParentClass)} != {AmrParentClassBytes}");
        if (sizeof(GpuAmrControl) != (int)AmrControlBytes)
            throw new InvalidOperationException($"GpuAmrControl size mismatch: {sizeof(GpuAmrControl)} != {AmrControlBytes}");
        if (sizeof(GpuReclassControl) != (int)AmrReclassControlBytes)
            throw new InvalidOperationException($"GpuReclassControl size mismatch: {sizeof(GpuReclassControl)} != {AmrReclassControlBytes}");
        if (sizeof(GpuSweAmrParams) != 128)
            throw new InvalidOperationException($"GpuSweAmrParams size mismatch: {sizeof(GpuSweAmrParams)} != 128");
        if (sizeof(GpuL3Churn) != 8)
            throw new InvalidOperationException($"GpuL3Churn size mismatch: {sizeof(GpuL3Churn)} != 8");
    }

    private void PlanStorage(
        ResidentSubBasin b,
        int owned,
        byte[]? bed,
        PublishedImage? image,
        int initialActiveCells,
        bool cold,
        ulong staticBytes,
        ulong profileBytes)
    {
        VerifyAmrStructSizes();
        var vk = _vk!;
        long range = vk.MaxStorageBufferRange & ~3u;
        long bedHeader = 12L * b.CellCount + 4;

        // Bed snapshots use a CLR byte array. Active surface cells live in a single
        // compact 64 B SSBO indexed by 26-bit 1-based baseId in BufDir.
        b.BedCapacity = (int)Math.Min(owned, (Math.Min(range, Array.MaxLength) - bedHeader) / 64);
        b.BedDonorCapacity = (int)Math.Min(owned, range / 64);
        long maxFineCells = 16L * owned;
        long maxRangeCells = range / (long)AmrCellBytes - 1;
        b.CellCapacity = (int)Math.Min(maxFineCells, Math.Min(MaxDirCellId, maxRangeCells));
        b.HaloCapacity = Math.Min(b.CellCapacity, Math.Max(4096, b.CellCapacity / 2));

        if (b.BedCapacity < 1 || b.BedDonorCapacity < 1 || b.CellCapacity < 1 || range < bedHeader)
            throw new InvalidOperationException("Watershed exceeds the Vulkan address range.");

        long denseAdaptiveBytes = DenseCellBytes * b.CellCapacity + 136L * owned;
        b.Sparse = vk.SupportsResidency && (ExerciseSparseStorage || denseAdaptiveBytes > DefaultMaxResidentVramBytes);
        if (!b.Sparse && (b.CellCapacity < maxFineCells || b.BedCapacity < owned))
            throw new InvalidOperationException("This watershed requires sparse Vulkan buffer residency.");

        int saved = image?.BedSlots ?? (bed == null ? 0 : BitConverter.ToInt32(bed, 12 * b.CellCount));
        if ((uint)saved > (uint)b.BedCapacity)
            throw new InvalidOperationException("Stored mobile bed exceeds the address range.");
        b.CommittedBed = b.Sparse ? saved : b.BedCapacity;

        if ((uint)initialActiveCells > (uint)b.CellCapacity)
            throw new InvalidOperationException("Stored adaptive surface cells exceed the address range.");
        int initCells = b.Sparse ? initialActiveCells : b.CellCapacity;

        ulong n = (ulong)b.CellCount;
        ulong dynamics = n * (ulong)Marshal.SizeOf<GpuDynCell>();
        ulong parentWorkBytes = n * AmrParentWorkBytes;
        ulong parentClassBytes = n * AmrParentClassBytes;
        ulong dirBytes = 2UL * n * 4UL;
        ulong bedStampsBytes = n * AmrBedStampBytes;
        ulong blockCount8 = (ulong)((b.Width + 7) >> 3) * (ulong)((b.Height + 7) >> 3);
        ulong reclassScratchBytes = 4UL * n + 12UL * Math.Max(1UL, blockCount8) + AmrReclassControlBytes;
        ulong l3Bytes = (ulong)b.L3Count * 12UL;

        if (Math.Max(dynamics, Math.Max(staticBytes, Math.Max(profileBytes, parentWorkBytes))) > (ulong)range)
            throw new InvalidOperationException("Dynamic field, terrain, profile table or parent work exceeds the Vulkan descriptor range.");

        ulong terrain = profileBytes + staticBytes + l3Bytes + AmrControlBytes;
        ulong fields = 2UL * dynamics + (ulong)LossBytes(b.CellCount);
        ulong parentAmr = dirBytes + parentWorkBytes + parentClassBytes + bedStampsBytes + reclassScratchBytes;
        ulong solids = (ulong)bedHeader + 64UL * (ulong)b.CommittedBed;

        ulong cellBytes = initCells == 0 ? 0UL : (2UL * AmrCellBytes + 2UL * AmrFluxAccumBytes) * (ulong)(initCells + 1);
        ulong haloBytes = 4UL * (ulong)Math.Min(b.HaloCapacity, initCells);
        ulong fineBytes = 4UL * (ulong)Math.Min(b.CellCount, initCells);
        int maxL0 = initCells == 0 ? 0 : Math.Min(b.CellCount, Math.Max(256, (initCells + 15) / 16));
        ulong bedWorkBytes = 4UL * (ulong)maxL0
            + 4UL * (ulong)Math.Min(b.CellCount, maxL0 * 5)
            + 64UL * (ulong)Math.Min(b.BedDonorCapacity, maxL0);
        ulong liquid = cellBytes + haloBytes + fineBytes + bedWorkBytes;

        const ulong sparseBlock = 16UL << 20;
        ulong maxBedBytes = (ulong)(bedHeader + 64L * b.BedCapacity);
        ulong initialBedLocal = b.Sparse
            ? Math.Min(maxBedBytes, ((solids + sparseBlock - 1UL) / sparseBlock) * sparseBlock)
            : solids;

        bool shared = dynamics > (ulong)Array.MaxLength;
        ulong sharedBytes = shared ? (fields + parentAmr) : 0UL;
        ulong commit = terrain + fields + initialBedLocal + Math.Max(parentAmr + liquid, cold && shared ? dynamics : 0UL);
        ulong localStage1 = cold ? (terrain + fields + initialBedLocal) : 0UL;
        ulong localRouting = terrain
            + (shared ? 0UL : fields + parentAmr)
            + initialBedLocal
            + (b.Sparse && vk.SparseSupportsHostFallback ? 0UL : liquid);
        ulong local = Math.Max(localStage1, localRouting);
        if (commit > DefaultMaxResidentVramBytes || ExerciseSparseStorage)
            vk.CheckWatershedBudget(local, commit, sharedBytes);
    }

    private void InitializeSlotStorage(ResidentSubBasin b, byte[]? bed, PublishedImage? image)
    {
        var vk = _vk!;
        long header = 12L * b.CellCount + 4;
        b.BufBedDelta = WorkBuffer(b, (ulong)(header + 64L * b.BedCapacity));
        vk.Commit(b.BufBedDelta, 0, (ulong)header + 64UL * (ulong)b.CommittedBed);
        long backedSlots = b.BufBedDelta.AllocatedBytes > (ulong)header
            ? (long)((b.BufBedDelta.AllocatedBytes - (ulong)header) / 64UL)
            : 0L;
        b.CommittedBed = (int)Math.Min(b.BedCapacity, Math.Max(b.CommittedBed, backedSlots));
        if (image != null) image.Restore(this, b, image.Bed, image.BedBytes, b.BufBedDelta);
        else if (bed == null) vk.BufferClear(b.BufBedDelta, 0, (ulong)header);
        else vk.BufferUpdate(b.BufBedDelta, 0, bed);
    }

    private void PrepareAmrStorage(ResidentSubBasin b, int initialActiveCells)
    {
        var vk = _vk!;
        ulong n = (ulong)b.CellCount;
        bool sharedParent = n * (ulong)Marshal.SizeOf<GpuDynCell>() > (ulong)Array.MaxLength;

        ulong cellBufferBytes = AmrCellBytes * (ulong)(b.CellCapacity + 1);
        ulong fluxBufferBytes = AmrFluxAccumBytes * (ulong)(b.CellCapacity + 1);

        for (int bank = 0; bank < 2; bank++)
        {
            b.BufCells[bank] = WorkBuffer(b, cellBufferBytes);
            b.BufDir[bank] = vk.CreateStorageBuffer(4UL * n, preferHost: sharedParent);
            b.BufFluxAccum[bank] = WorkBuffer(b, fluxBufferBytes);
            vk.BufferClear(b.BufDir[bank]!, 0UL, 4UL * n);
        }

        b.BufHalo = WorkBuffer(b, 4UL * (ulong)Math.Max(4, b.HaloCapacity));
        b.BufFineParents = WorkBuffer(b, 4UL * (ulong)Math.Max(4, b.CellCount));
        b.BufParentWork = vk.CreateStorageBuffer(AmrParentWorkBytes * n, preferHost: sharedParent);
        b.BufParentClass = vk.CreateStorageBuffer(AmrParentClassBytes * n, preferHost: sharedParent);
        b.BufBedDonor = WorkBuffer(b, 4UL * (ulong)Math.Max(4, b.CellCount));
        b.BufBedGather = WorkBuffer(b, 4UL * (ulong)Math.Max(4, b.CellCount));
        b.BufBedStamps = vk.CreateStorageBuffer(AmrBedStampBytes * n, preferHost: sharedParent);
        b.BufBedStrips = WorkBuffer(b, 64UL * (ulong)Math.Max(1, b.BedDonorCapacity));
        b.BufAmrCtrl = vk.CreateStorageBuffer(AmrControlBytes, indirect: true);
        b.BufL3Churn = vk.CreateStorageBuffer(8UL * (ulong)b.L3Count);
        b.BufL3Due = vk.CreateStorageBuffer(4UL * (ulong)b.L3Count);
        ulong blockCount8 = Math.Max(1UL, (ulong)((b.Width + 7) >> 3) * (ulong)((b.Height + 7) >> 3));
        b.BufReclassParents = vk.CreateStorageBuffer(4UL * Math.Max(1UL, n), preferHost: sharedParent);
        b.BufReclassBlocks = vk.CreateStorageBuffer(12UL * blockCount8);
        b.BufReclassCtrl = vk.CreateStorageBuffer(AmrReclassControlBytes, indirect: true);

        vk.BufferClear(b.BufParentWork, 0UL, AmrParentWorkBytes * n);
        vk.BufferClear(b.BufParentClass, 0UL, AmrParentClassBytes * n);
        vk.BufferClear(b.BufBedStamps, 0UL, AmrBedStampBytes * n);
        vk.BufferClear(b.BufAmrCtrl, 0UL, AmrControlBytes);
        vk.BufferClear(b.BufL3Churn, 0UL, 8UL * (ulong)b.L3Count);
        vk.BufferClear(b.BufReclassBlocks, 0UL, 4UL * blockCount8);
        vk.BufferClear(b.BufReclassCtrl, 0UL, AmrReclassControlBytes);

        b.UpstreamTree.Reset();
        UploadL3DueOnWorker(b);

        b.ActiveBank = 0;
        b.BedEpoch = 0u;
        b.ActiveCellsCount = 0;
        b.ParentClassInitialized = false;
        b.CommittedBedDonors = 0;
        b.CommittedCells = -1;
        BackCells(b, b.Sparse ? initialActiveCells : b.CellCapacity);
    }

    private void CountStorage(ResidentSubBasin b)
    {
        long local = 0;
        foreach (var buffer in BasinBuffers(b))
            if (buffer != null) local += (long)buffer.LocalBytes;
        b.VramBytes = local;
        RecalcVramStatsOnWorker();
    }

    private void BackCells(ResidentSubBasin b, int requested)
    {
        if (requested <= b.CommittedCells) return;
        if (requested > b.CellCapacity)
            throw new InsufficientMemoryException($"Adaptive surface cells required {requested}, addressable {b.CellCapacity}.");

        var vk = _vk!;
        int prior = b.CommittedCells;

        if (requested > 0)
        {
            ulong cellBytes = AmrCellBytes * (ulong)(requested + 1);
            ulong fluxBytes = AmrFluxAccumBytes * (ulong)(requested + 1);
            int haloCount = Math.Min(b.HaloCapacity, requested);
            int fineCount = Math.Min(b.CellCount, requested);
            // Every L0 donor owns 16 cells, bounding donor/gather/strip slots tightly.
            int maxL0 = Math.Min(b.CellCount, Math.Max(256, (requested + 15) / 16));
            int maxGather = Math.Min(b.CellCount, maxL0 * 5);
            int maxStrips = Math.Min(b.BedDonorCapacity, maxL0);

            vk.Commit(b.BufCells[0]!, 0UL, cellBytes);
            vk.Commit(b.BufCells[1]!, 0UL, cellBytes);
            vk.Commit(b.BufFluxAccum[0]!, 0UL, fluxBytes);
            vk.Commit(b.BufFluxAccum[1]!, 0UL, fluxBytes);
            vk.Commit(b.BufHalo!, 0UL, 4UL * (ulong)haloCount);
            vk.Commit(b.BufFineParents!, 0UL, 4UL * (ulong)fineCount);
            vk.Commit(b.BufBedDonor!, 0UL, 4UL * (ulong)maxL0);
            vk.Commit(b.BufBedGather!, 0UL, 4UL * (ulong)maxGather);
            vk.Commit(b.BufBedStrips!, 0UL, 64UL * (ulong)maxStrips);

            if (prior <= 0)
            {
                vk.BufferClear(b.BufCells[0]!, 0UL, AmrCellBytes);
                vk.BufferClear(b.BufCells[1]!, 0UL, AmrCellBytes);
            }
            ulong fluxStart = prior > 0 ? AmrFluxAccumBytes * (ulong)(prior + 1) : 0UL;
            if (fluxBytes > fluxStart)
            {
                vk.BufferClear(b.BufFluxAccum[0]!, fluxStart, fluxBytes - fluxStart);
                vk.BufferClear(b.BufFluxAccum[1]!, fluxStart, fluxBytes - fluxStart);
            }
            b.CommittedBedDonors = Math.Max(b.CommittedBedDonors, maxL0);
        }

        b.CommittedCells = requested;
        if (prior >= 0) CountStorage(b);
    }

    private const ulong AmrCtrlTotalCellsNeededOffset = 444UL;
    private const ulong AmrCtrlBedRequestsOffset = 492UL;

    private int AdmitCells(ResidentSubBasin b)
    {
        var vk = _vk!;
        int needed = BitConverter.ToInt32(vk.BufferGetData(b.BufAmrCtrl!, AmrCtrlTotalCellsNeededOffset, 4), 0);
        if (needed > b.CommittedCells)
            BackCells(b, needed);
        return needed;
    }

    private void BackBed(ResidentSubBasin b, int requested)
    {
        if (requested <= b.CommittedBed) return;
        if (requested > b.BedCapacity)
            throw new InsufficientMemoryException($"Mobile bed slots needed {requested}, addressable {b.BedCapacity}.");

        var vk = _vk!;
        long header = 12L * b.CellCount + 4;
        vk.Commit(b.BufBedDelta!, 0UL, (ulong)header + 64UL * (ulong)requested);
        long backedSlots = b.BufBedDelta!.AllocatedBytes > (ulong)header
            ? (long)((b.BufBedDelta.AllocatedBytes - (ulong)header) / 64UL)
            : 0L;
        b.CommittedBed = (int)Math.Min(b.BedCapacity, Math.Max(requested, backedSlots));
        CountStorage(b);
    }

    private void AdmitBed(ResidentSubBasin b, ref int knownBedUsed)
    {
        var vk = _vk!;
        Span<byte> reqBuf = stackalloc byte[4];
        vk.EndListAndRead(b.BufAmrCtrl!, AmrCtrlBedRequestsOffset, reqBuf);
        int requests = BitConverter.ToInt32(reqBuf);
        if (requests > 0)
        {
            Span<byte> usedBuf = stackalloc byte[4];
            vk.BufferGetData(b.BufBedDelta!, 12UL * (ulong)b.CellCount, usedBuf);
            int used = BitConverter.ToInt32(usedBuf);
            int need = Math.Min(b.CellCount, checked(used + requests));
            knownBedUsed = need;
            BackBed(b, need);
        }
        vk.ComputeListBegin();
    }
}
