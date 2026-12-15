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
    private const long MaxDirCellId = 0x03ffffffL; // 26-bit 1-based baseId in BufDir (67,108,863 cells)
    private const long DenseCellBytes = 2L * (long)AmrCellBytes + 2L * (long)AmrFluxAccumBytes + 4L;

    internal bool ExerciseSparseStorage { get; init; }
    internal bool SupportsSparseStorage => _vk!.SupportsResidency;
    internal int CommittedWetSlots => _primaryBasin?.CommittedCells ?? 0;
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
        ulong l3Bytes = (ulong)b.L3Count * 12UL;

        if (Math.Max(dynamics, Math.Max(staticBytes, Math.Max(profileBytes, parentWorkBytes))) > (ulong)range)
            throw new InvalidOperationException("Dynamic field, terrain, profile table or parent work exceeds the Vulkan descriptor range.");

        ulong terrain = profileBytes + staticBytes + l3Bytes + AmrControlBytes;
        ulong fields = 2UL * dynamics + (ulong)LossBytes(b.CellCount);
        ulong parentAmr = dirBytes + parentWorkBytes + parentClassBytes + bedStampsBytes;
        ulong solids = (ulong)bedHeader + 64UL * (ulong)b.CommittedBed;

        ulong cellBytes = initCells == 0 ? 0UL : (2UL * AmrCellBytes + 2UL * AmrFluxAccumBytes) * (ulong)(initCells + 1);
        ulong haloBytes = 4UL * (ulong)Math.Min(b.HaloCapacity, initCells);
        ulong fineBytes = 4UL * (ulong)Math.Min(b.CellCount, initCells);
        int maxL0 = initCells == 0 ? 0 : Math.Min(b.CellCount, Math.Max(256, (initCells + 15) / 16));
        ulong bedWorkBytes = 4UL * (ulong)maxL0
            + 4UL * (ulong)Math.Min(b.CellCount, maxL0 * 5)
            + 64UL * (ulong)Math.Min(b.BedDonorCapacity, maxL0);
        ulong liquid = cellBytes + haloBytes + fineBytes + bedWorkBytes;

        bool shared = dynamics > (ulong)Array.MaxLength;
        ulong sharedBytes = shared ? (fields + parentAmr) : 0UL;
        ulong commit = terrain + fields + parentAmr + solids + Math.Max(liquid, cold && shared ? dynamics : 0UL);
        ulong local = terrain + (shared && !cold ? 0UL : fields) + (shared ? 0UL : parentAmr) + (b.Sparse ? 0UL : solids + liquid);
        if (commit > DefaultMaxResidentVramBytes || ExerciseSparseStorage)
            vk.CheckWatershedBudget(local, commit, sharedBytes);
    }

    private void InitializeSlotStorage(ResidentSubBasin b, byte[]? bed, PublishedImage? image)
    {
        var vk = _vk!;
        long header = 12L * b.CellCount + 4;
        b.BufBedDelta = WorkBuffer(b, (ulong)(header + 64L * b.BedCapacity));
        vk.Commit(b.BufBedDelta, 0, (ulong)header + 64UL * (ulong)b.CommittedBed);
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

        vk.BufferClear(b.BufParentWork, 0UL, AmrParentWorkBytes * n);
        vk.BufferClear(b.BufParentClass, 0UL, AmrParentClassBytes * n);
        vk.BufferClear(b.BufBedStamps, 0UL, AmrBedStampBytes * n);
        vk.BufferClear(b.BufAmrCtrl, 0UL, AmrControlBytes);
        vk.BufferClear(b.BufL3Churn, 0UL, 8UL * (ulong)b.L3Count);

        b.UpstreamTree.Reset();
        UploadL3DueOnWorker(b);

        b.ActiveBank = 0;
        b.BedEpoch = 0u;
        b.ActiveCellsCount = 0;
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

    private void AdmitBed(ResidentSubBasin b)
    {
        var vk = _vk!;
        vk.ComputeListEnd();
        int requests = BitConverter.ToInt32(vk.BufferGetData(b.BufAmrCtrl!, AmrCtrlBedRequestsOffset, 4), 0);
        if (requests > 0)
        {
            int used = BitConverter.ToInt32(vk.BufferGetData(b.BufBedDelta!, 12UL * (ulong)b.CellCount, 4), 0);
            int need = Math.Min(b.CellCount, checked(used + requests));
            if (need > b.BedCapacity)
                throw new InsufficientMemoryException($"Mobile bed slots needed {need}, addressable {b.BedCapacity}.");
            if (need > b.CommittedBed)
            {
                vk.Commit(b.BufBedDelta!, 0UL, 12UL * (ulong)b.CellCount + 4UL + 64UL * (ulong)need);
                b.CommittedBed = need;
                CountStorage(b);
            }
        }
        vk.ComputeListBegin();
    }
}
