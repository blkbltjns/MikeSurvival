using System;
using System.Runtime.InteropServices;
using System.Threading;

namespace MikeSurvival.GpuCompute;

public sealed partial class GpuWatershedCompute
{
    private const ulong AdaptiveCellBytes = 64UL;
    private const ulong AdaptiveParentWorkBytes = 24UL;
    private const ulong AdaptiveParentClassBytes = 16UL;
    private const ulong AdaptiveBedStampBytes = 8UL;
    private const ulong AdaptiveControlBytes = 176UL;
    private const ulong AdaptiveReclassControlBytes = 112UL;
    private const ulong AdaptiveSurfaceFlowParamsBytes = 80UL;
    private const ulong GroundClockBytes = 32UL;
    private const ulong VertParamsHeaderBytes = 144UL;
    private const ulong ClipParamsBytes = 52UL;

    // 15-bit fine coordinates in Cell.meta.x (0..32767) cap each parent axis at 32768 / 4 = 8192 (16.384 km).
    private const int MaxParentAxisCells = 8192;
    private const long MaxDirectoryCellId = 0x03ffffffL; // 26-bit 1-based baseId in BufCellDirectory (67,108,863 cells)
    private const long DenseCellBytes = 2L * (long)AdaptiveCellBytes;
    private const ulong SparseBlockBytes = 16UL << 20;

    // Per-parent dense adaptive resident bytes:
    //   2 * 4 B BufCellDirectory + 24 B BufParentWork + 16 B BufParentClass + 8 B BufBedStamps
    // + 4 B BufReclassParents + 64 B BufBedDelta patch + 4 B BufFineParents + 4 B BufBedDonor + 4 B BufBedGather = 132 B.
    private const long DensePerParentAdaptiveBytes =
        (2L * 4L)
        + (long)AdaptiveParentWorkBytes
        + (long)AdaptiveParentClassBytes
        + (long)AdaptiveBedStampBytes
        + 4L + 64L + 4L + 4L + 4L;

    private const ulong AdaptiveCtrlBedRequestsOffsetBytes = 156UL;

    private volatile bool _supportsSparseStorage;

    internal bool ExerciseSparseStorage { get; init; }
    internal bool SupportsSparseStorage
    {
        get
        {
            ThrowIfDisposed();
            return _supportsSparseStorage;
        }
    }

    internal int CommittedSurfaceCells => _primaryBasin is { } b ? Volatile.Read(ref b.CommittedCells) : 0;
    internal int ActiveCellsCount => _primaryBasin is { } b ? Volatile.Read(ref b.ActiveCellsCount) : 0;

    internal unsafe (uint[] Levels, uint ActiveParents, uint ActiveCells) ReadAdaptiveStats()
    {
        return RunOnGpuThread(() =>
        {
            var b = EnsurePrimaryBasinOnWorker();
            var ctrl = ReadAdaptiveControl(b);
            var levels = new uint[6];
            for (int i = 0; i < 6; i++)
                levels[i] = ctrl.LevelCounts[i];
            return (levels, ctrl.ActiveParents, ctrl.ActiveCells);
        });
    }

    internal unsafe (
        uint ErodibleHalfMeterParents,
        uint BedSlotsUsed,
        int CommittedBed,
        uint ActiveTiles,
        double OutletOutflowM3,
        double SedimentOutflowM3) ReadAdaptiveDiagnostics()
    {
        return RunOnGpuThread(() =>
        {
            var b = EnsurePrimaryBasinOnWorker();
            var ctrl = ReadAdaptiveControl(b);
            Span<byte> activeTileBytes = stackalloc byte[4];
            _vk!.BufferGetData(b.BufTileList!, 0UL, activeTileBytes);
            uint activeTiles = BitConverter.ToUInt32(activeTileBytes);
            double outletVol = 0.0, solids = 0.0;
            int outCount = b.Descriptor.OutletFaces.Count;
            if (outCount > 0)
            {
                uint[] raw = FromBytes<uint>(_vk.BufferGetData(b.BufOutletOutflow!, 0UL, (ulong)(OutletWords * outCount * 4)));
                for (int f = 0; f < outCount; f++)
                {
                    outletVol += BitConverter.UInt32BitsToSingle(raw[OutletWords * f + 1]);
                    solids += BitConverter.UInt32BitsToSingle(raw[OutletWords * f + 3]);
                }
            }
            return (ctrl.ErodibleHalfMeterParents, ctrl.BedSlotsUsed, b.CommittedBed, activeTiles, outletVol, solids);
        });
    }

    private VulkanComputeDevice.GpuBuffer CreateAdaptiveWorkBuffer(ResidentSubBasin b, ulong sizeBytes)
        => b.Sparse
            ? _vk!.CreateSparseStorageBuffer(Math.Max(sizeBytes, 16UL))
            : _vk!.CreateStorageBuffer(Math.Max(sizeBytes, 16UL));

    private static ulong RoundUpSparseBytes(ulong requestedBytes, ulong virtualMaxBytes, bool sparse)
    {
        if (requestedBytes == 0UL)
            return 0UL;
        if (!sparse)
            return requestedBytes;
        ulong rounded = ((requestedBytes + SparseBlockBytes - 1UL) / SparseBlockBytes) * SparseBlockBytes;
        return Math.Min(virtualMaxBytes, rounded);
    }

    private static void ComputeWorkingSetSizes(
        int cellCount,
        int bedDonorCapacity,
        int activeCells,
        out ulong singleBankCellBytes,
        out ulong fineParentBytes,
        out ulong bedDonorBytes,
        out ulong bedGatherBytes,
        out ulong bedStripBytes)
    {
        if (activeCells <= 0)
        {
            singleBankCellBytes = 0UL;
            fineParentBytes = 0UL;
            bedDonorBytes = 0UL;
            bedGatherBytes = 0UL;
            bedStripBytes = 0UL;
            return;
        }
        singleBankCellBytes = AdaptiveCellBytes * (ulong)(activeCells + 1);
        fineParentBytes = 4UL * (ulong)Math.Min(cellCount, activeCells);
        // Every W0 (0.5 m) bedload donor parent owns 16 active cells, bounding donor/gather/strip slots tightly.
        int maxHalfMeterParents = Math.Min(cellCount, Math.Max(256, (activeCells + 15) / 16));
        bedDonorBytes = 4UL * (ulong)maxHalfMeterParents;
        bedGatherBytes = 4UL * (ulong)Math.Min(cellCount, maxHalfMeterParents * 5);
        bedStripBytes = 64UL * (ulong)Math.Min(bedDonorCapacity, maxHalfMeterParents);
    }

    private static unsafe void VerifyAdaptiveStructSizes()
    {
        if (sizeof(GpuStaticCell) != 20)
            throw new InvalidOperationException($"GpuStaticCell size mismatch: {sizeof(GpuStaticCell)} != 20");
        if (sizeof(GpuDynCell) != 32)
            throw new InvalidOperationException($"GpuDynCell size mismatch: {sizeof(GpuDynCell)} != 32");
        if (sizeof(GpuClimateAccumCell) != 16)
            throw new InvalidOperationException($"GpuClimateAccumCell size mismatch: {sizeof(GpuClimateAccumCell)} != 16");
        if (sizeof(GpuVertParams) != (int)VertParamsHeaderBytes)
            throw new InvalidOperationException($"GpuVertParams size mismatch: {sizeof(GpuVertParams)} != {VertParamsHeaderBytes}");
        if (sizeof(GpuGroundClock) != (int)GroundClockBytes)
            throw new InvalidOperationException($"GpuGroundClock size mismatch: {sizeof(GpuGroundClock)} != {GroundClockBytes}");
        if (sizeof(GpuAdaptiveSurfaceCell) != (int)AdaptiveCellBytes)
            throw new InvalidOperationException($"GpuAdaptiveSurfaceCell size mismatch: {sizeof(GpuAdaptiveSurfaceCell)} != {AdaptiveCellBytes}");
        if (sizeof(GpuParentWork) != (int)AdaptiveParentWorkBytes)
            throw new InvalidOperationException($"GpuParentWork size mismatch: {sizeof(GpuParentWork)} != {AdaptiveParentWorkBytes}");
        if (sizeof(GpuParentClass) != (int)AdaptiveParentClassBytes)
            throw new InvalidOperationException($"GpuParentClass size mismatch: {sizeof(GpuParentClass)} != {AdaptiveParentClassBytes}");
        if (sizeof(GpuAdaptiveControl) != (int)AdaptiveControlBytes)
            throw new InvalidOperationException($"GpuAdaptiveControl size mismatch: {sizeof(GpuAdaptiveControl)} != {AdaptiveControlBytes}");
        if (sizeof(GpuReclassControl) != (int)AdaptiveReclassControlBytes)
            throw new InvalidOperationException($"GpuReclassControl size mismatch: {sizeof(GpuReclassControl)} != {AdaptiveReclassControlBytes}");
        if (sizeof(GpuAdaptiveSurfaceFlowParams) != (int)AdaptiveSurfaceFlowParamsBytes)
            throw new InvalidOperationException($"GpuAdaptiveSurfaceFlowParams size mismatch: {sizeof(GpuAdaptiveSurfaceFlowParams)} != {AdaptiveSurfaceFlowParamsBytes}");
        if (sizeof(GpuClipParams) != (int)ClipParamsBytes)
            throw new InvalidOperationException($"GpuClipParams size mismatch: {sizeof(GpuClipParams)} != {ClipParamsBytes}");
    }

    private IDisposable? PlanStorage(
        ResidentSubBasin b,
        int owned,
        byte[]? bed,
        MappedSnapshotFile? image,
        int initialActiveCells,
        bool cold,
        ulong staticBytes,
        ulong profileBytes)
    {
        VerifyAdaptiveStructSizes();
        if (b.Width > MaxParentAxisCells || b.Height > MaxParentAxisCells)
            throw new InvalidOperationException($"Watershed dimensions {b.Width}x{b.Height} exceed the {MaxParentAxisCells}x{MaxParentAxisCells} fine-coordinate limit.");

        var vk = _vk!;
        long rangeBytes = vk.MaxStorageBufferRangeBytes & ~3u;
        long bedHeaderBytes = BedDeltaLayout.HeaderBytes(b.CellCount);

        // Bed snapshots use a .NET byte array. Active surface cells live in a single
        // compact 64 B SSBO indexed by 26-bit 1-based baseId in BufCellDirectory.
        b.BedCapacity = (int)Math.Min(owned, (Math.Min(rangeBytes, Array.MaxLength) - bedHeaderBytes) / 64L);
        b.BedDonorCapacity = (int)Math.Min(owned, rangeBytes / 64L);
        long maxHalfMeterCells = 16L * owned;
        long maxRangeCells = rangeBytes / (long)AdaptiveCellBytes - 1L;
        b.CellCapacity = (int)Math.Min(maxHalfMeterCells, Math.Min(MaxDirectoryCellId, maxRangeCells));

        if (b.BedCapacity < 1 || b.BedDonorCapacity < 1 || b.CellCapacity < 1 || rangeBytes < bedHeaderBytes)
            throw new InvalidOperationException("Watershed exceeds the Vulkan storage buffer address range.");

        long denseAdaptiveBytes = DenseCellBytes * b.CellCapacity + DensePerParentAdaptiveBytes * owned;
        bool exceedsDenseLimits = denseAdaptiveBytes > DefaultMaxResidentStorageBytes
            || b.CellCapacity < maxHalfMeterCells
            || b.BedCapacity < owned;
        b.Sparse = vk.SupportsSparseBuffers && (ExerciseSparseStorage || exceedsDenseLimits);
        if (!b.Sparse && (b.CellCapacity < maxHalfMeterCells || b.BedCapacity < owned))
            throw new InvalidOperationException("This watershed requires sparse Vulkan buffer residency.");

        int savedBedSlots = image?.BedSlots ?? (bed == null ? 0 : BitConverter.ToInt32(bed, BedDeltaLayout.SlotCountByteOffset(b.CellCount)));
        if ((uint)savedBedSlots > (uint)b.BedCapacity)
            throw new InvalidOperationException("Stored mobile bed exceeds the addressable bed patch range.");
        b.CommittedBed = b.Sparse ? savedBedSlots : b.BedCapacity;

        if ((uint)initialActiveCells > (uint)b.CellCapacity)
            throw new InvalidOperationException("Stored adaptive surface cells exceed the addressable cell range.");
        int initCells = b.Sparse ? initialActiveCells : b.CellCapacity;

        ulong n = (ulong)b.CellCount;
        ulong dynamicsBytes = n * (ulong)Marshal.SizeOf<GpuDynCell>();
        ulong parentWorkBytes = n * AdaptiveParentWorkBytes;
        ulong parentClassBytes = n * AdaptiveParentClassBytes;
        ulong directoryBankBytes = 2UL * n * 4UL;
        ulong bedStampsBytes = n * AdaptiveBedStampBytes;
        ulong reclassParentsBytes = 4UL * Math.Max(1UL, n);
        ulong blockCount8 = Math.Max(1UL, (ulong)((b.Width + 7) >> 3) * (ulong)((b.Height + 7) >> 3));
        ulong reclassBlocksBytes = 12UL * blockCount8;

        ulong largestSingleDescriptor = Math.Max(
            dynamicsBytes,
            Math.Max(staticBytes, Math.Max(profileBytes, Math.Max(parentWorkBytes, reclassBlocksBytes))));
        if (largestSingleDescriptor > (ulong)rangeBytes)
            throw new InvalidOperationException("Dynamic field, terrain, profile table, parent work, or reclassify blocks exceed the Vulkan descriptor range.");

        ulong outletBytes = 4UL * OutletWords * (ulong)Math.Max(1, b.Descriptor.OutletFaces.Count);
        if (outletBytes > (ulong)rangeBytes || outletBytes > (ulong)Array.MaxLength)
            throw new InsufficientMemoryException("Exterior outlet controls exceed the device or upload range.");

        ulong terrainBytes = profileBytes + staticBytes + AdaptiveControlBytes + AdaptiveReclassControlBytes + outletBytes + reclassBlocksBytes;
        ulong fieldBytes = 2UL * dynamicsBytes + (ulong)LossBytes(b.CellCount);
        ulong parentAdaptiveBytes = directoryBankBytes + parentWorkBytes + parentClassBytes + bedStampsBytes + reclassParentsBytes;
        ulong rawBedBytes = (ulong)bedHeaderBytes + 64UL * (ulong)b.CommittedBed;

        ulong maxBedBytes = (ulong)(bedHeaderBytes + 64L * b.BedCapacity);
        ulong initialBedLocalBytes = RoundUpSparseBytes(rawBedBytes, maxBedBytes, b.Sparse);

        ComputeWorkingSetSizes(
            b.CellCount,
            b.BedDonorCapacity,
            initCells,
            out ulong singleBankCellBytes,
            out ulong fineParentBytes,
            out ulong bedDonorBytes,
            out ulong bedGatherBytes,
            out ulong bedStripBytes);

        ulong maxSingleBankCellBytes = AdaptiveCellBytes * (ulong)(b.CellCapacity + 1);
        ulong maxFineParentBytes = 4UL * (ulong)Math.Max(4, b.CellCount);
        ulong maxBedStripBytes = 64UL * (ulong)Math.Max(1, b.BedDonorCapacity);
        ulong workingSetBytes =
            2UL * RoundUpSparseBytes(singleBankCellBytes, maxSingleBankCellBytes, b.Sparse)
            + RoundUpSparseBytes(fineParentBytes, maxFineParentBytes, b.Sparse)
            + RoundUpSparseBytes(bedDonorBytes, maxFineParentBytes, b.Sparse)
            + RoundUpSparseBytes(bedGatherBytes, maxFineParentBytes, b.Sparse)
            + RoundUpSparseBytes(bedStripBytes, maxBedStripBytes, b.Sparse);

        bool sharedHostParentFields = dynamicsBytes > (ulong)Array.MaxLength;
        ulong sharedHostBytes = sharedHostParentFields ? (fieldBytes + parentAdaptiveBytes) : 0UL;
        ulong commitBytes = terrainBytes + fieldBytes + initialBedLocalBytes
            + Math.Max(parentAdaptiveBytes + workingSetBytes, cold && sharedHostParentFields ? dynamicsBytes : 0UL);
        ulong localSeasonalSpinupBytes = cold ? (terrainBytes + fieldBytes + initialBedLocalBytes) : 0UL;
        ulong localRoutingBytes = terrainBytes
            + (sharedHostParentFields ? 0UL : fieldBytes + parentAdaptiveBytes)
            + initialBedLocalBytes
            + (b.Sparse && vk.SparseSupportsHostFallback ? 0UL : workingSetBytes);
        ulong localBytes = Math.Max(localSeasonalSpinupBytes, localRoutingBytes);

        var plan = vk.PlanLoad(localBytes, commitBytes, sharedHostBytes);
        try
        {
            if (plan != null || commitBytes > DefaultMaxResidentStorageBytes || ExerciseSparseStorage)
                vk.CheckDeviceAndHostMemoryBudget(localBytes, commitBytes, sharedHostBytes);
            return plan;
        }
        catch
        {
            plan?.Dispose();
            throw;
        }
    }

    private void InitializeSlotStorage(ResidentSubBasin b, byte[]? bed, MappedSnapshotFile? image)
    {
        var vk = _vk!;
        long headerBytes = BedDeltaLayout.HeaderBytes(b.CellCount);
        b.BufBedDelta = CreateAdaptiveWorkBuffer(b, (ulong)(headerBytes + 64L * b.BedCapacity));
        vk.BindSparseBufferRange(b.BufBedDelta, 0UL, (ulong)headerBytes + 64UL * (ulong)b.CommittedBed);
        long backedSlots = b.BufBedDelta.CommittedBytes > (ulong)headerBytes
            ? (long)((b.BufBedDelta.CommittedBytes - (ulong)headerBytes) / 64UL)
            : 0L;
        b.CommittedBed = (int)Math.Min(b.BedCapacity, Math.Max(b.CommittedBed, backedSlots));
        if (image != null) image.Restore(this, image.Bed, image.BedBytes, b.BufBedDelta);
        else if (bed == null) vk.BufferClear(b.BufBedDelta, 0UL, (ulong)headerBytes);
        else vk.BufferUpdate(b.BufBedDelta, 0UL, bed);
    }

    private void PrepareAdaptiveStorage(ResidentSubBasin b, int initialActiveCells)
    {
        var vk = _vk!;
        ulong n = (ulong)b.CellCount;
        bool sharedParent = n * (ulong)Marshal.SizeOf<GpuDynCell>() > (ulong)Array.MaxLength;

        ulong cellBufferBytes = AdaptiveCellBytes * (ulong)(b.CellCapacity + 1);
        for (int bank = 0; bank < 2; bank++)
        {
            b.BufCells[bank] = CreateAdaptiveWorkBuffer(b, cellBufferBytes);
            b.BufCellDirectory[bank] = vk.CreateStorageBuffer(4UL * n, preferHost: sharedParent);
            vk.BufferClear(b.BufCellDirectory[bank]!, 0UL, 4UL * n);
        }

        b.BufFineParents = CreateAdaptiveWorkBuffer(b, 4UL * (ulong)Math.Max(4, b.CellCount));
        b.BufParentWork = vk.CreateStorageBuffer(AdaptiveParentWorkBytes * n, preferHost: sharedParent);
        b.BufParentClass = vk.CreateStorageBuffer(AdaptiveParentClassBytes * n, preferHost: sharedParent);
        b.BufBedDonor = CreateAdaptiveWorkBuffer(b, 4UL * (ulong)Math.Max(4, b.CellCount));
        b.BufBedGather = CreateAdaptiveWorkBuffer(b, 4UL * (ulong)Math.Max(4, b.CellCount));
        b.BufBedStamps = vk.CreateStorageBuffer(AdaptiveBedStampBytes * n, preferHost: sharedParent);
        b.BufBedStrips = CreateAdaptiveWorkBuffer(b, 64UL * (ulong)Math.Max(1, b.BedDonorCapacity));
        b.BufAdaptiveCtrl = vk.CreateStorageBuffer(AdaptiveControlBytes, indirect: true);
        ulong blockCount8 = Math.Max(1UL, (ulong)((b.Width + 7) >> 3) * (ulong)((b.Height + 7) >> 3));
        b.BufReclassParents = vk.CreateStorageBuffer(4UL * Math.Max(1UL, n), preferHost: sharedParent);
        b.BufReclassBlocks = vk.CreateStorageBuffer(12UL * blockCount8);
        b.BufReclassCtrl = vk.CreateStorageBuffer(AdaptiveReclassControlBytes, indirect: true);

        vk.BufferClear(b.BufParentWork, 0UL, AdaptiveParentWorkBytes * n);
        vk.BufferClear(b.BufParentClass, 0UL, AdaptiveParentClassBytes * n);
        vk.BufferClear(b.BufBedStamps, 0UL, AdaptiveBedStampBytes * n);
        vk.BufferClear(b.BufAdaptiveCtrl, 0UL, AdaptiveControlBytes);
        vk.BufferClear(b.BufReclassBlocks, 0UL, 4UL * blockCount8);
        vk.BufferClear(b.BufReclassCtrl, 0UL, AdaptiveReclassControlBytes);

        b.ActiveBank = 0;
        b.BedEpoch = 0u;
        Volatile.Write(ref b.ActiveCellsCount, 0);
        b.ParentClassInitialized = false;
        b.CellsZeroSlotInitialized = false;
        Volatile.Write(ref b.CommittedCells, 0);
        BackCells(b, b.Sparse ? initialActiveCells : b.CellCapacity, countStorage: false);
    }

    private void CountStorage(ResidentSubBasin b)
    {
        long local = 0L;
        ulong hostFallback = 0UL;
        foreach (var buffer in BasinBuffers(b))
        {
            if (buffer != null)
            {
                local += (long)buffer.LocalBytes;
                hostFallback += buffer.HostFallbackBytes;
            }
        }
        b.VramBytes = local;
        b.HostFallbackBytes = hostFallback;
        RecalcVramStatsOnWorker();
    }

    private void BackCells(ResidentSubBasin b, int requestedCells, bool countStorage = true)
    {
        int currentCommitted = Volatile.Read(ref b.CommittedCells);
        if (requestedCells <= currentCommitted)
            return;
        if (requestedCells > b.CellCapacity)
            throw new InsufficientMemoryException($"Adaptive surface cells required {requestedCells}, addressable {b.CellCapacity}.");

        var vk = _vk!;
        if (requestedCells > 0)
        {
            ComputeWorkingSetSizes(
                b.CellCount,
                b.BedDonorCapacity,
                requestedCells,
                out ulong cellBytes,
                out ulong fineParentBytes,
                out ulong bedDonorBytes,
                out ulong bedGatherBytes,
                out ulong bedStripBytes);

            vk.BindSparseBufferRange(b.BufCells[0]!, 0UL, cellBytes);
            vk.BindSparseBufferRange(b.BufCells[1]!, 0UL, cellBytes);
            vk.BindSparseBufferRange(b.BufFineParents!, 0UL, fineParentBytes);
            vk.BindSparseBufferRange(b.BufBedDonor!, 0UL, bedDonorBytes);
            vk.BindSparseBufferRange(b.BufBedGather!, 0UL, bedGatherBytes);
            vk.BindSparseBufferRange(b.BufBedStrips!, 0UL, bedStripBytes);

            if (!b.CellsZeroSlotInitialized)
            {
                vk.BufferClear(b.BufCells[0]!, 0UL, AdaptiveCellBytes);
                vk.BufferClear(b.BufCells[1]!, 0UL, AdaptiveCellBytes);
                b.CellsZeroSlotInitialized = true;
            }
        }

        Volatile.Write(ref b.CommittedCells, requestedCells);
        if (countStorage)
            CountStorage(b);
    }

    private void BackBed(ResidentSubBasin b, int requestedSlots)
    {
        if (requestedSlots <= b.CommittedBed)
            return;
        if (requestedSlots > b.BedCapacity)
            throw new InsufficientMemoryException($"Mobile bed slots needed {requestedSlots}, addressable {b.BedCapacity}.");

        var vk = _vk!;
        long headerBytes = BedDeltaLayout.HeaderBytes(b.CellCount);
        vk.BindSparseBufferRange(b.BufBedDelta!, 0UL, (ulong)headerBytes + 64UL * (ulong)requestedSlots);
        long backedSlots = b.BufBedDelta!.CommittedBytes > (ulong)headerBytes
            ? (long)((b.BufBedDelta.CommittedBytes - (ulong)headerBytes) / 64UL)
            : 0L;
        b.CommittedBed = (int)Math.Min(b.BedCapacity, Math.Max(requestedSlots, backedSlots));
        CountStorage(b);
    }

    private void AdmitBed(ResidentSubBasin b, ref int knownBedUsed)
    {
        var vk = _vk!;
        Span<byte> reqBuf = stackalloc byte[4];
        Span<byte> usedBuf = stackalloc byte[4];
        vk.SubmitAndReadBufferPair(
            b.BufAdaptiveCtrl!, AdaptiveCtrlBedRequestsOffsetBytes, reqBuf,
            b.BufBedDelta!, (ulong)BedDeltaLayout.SlotCountByteOffset(b.CellCount), usedBuf);
        int requests = BitConverter.ToInt32(reqBuf);
        if (requests > 0)
        {
            int used = BitConverter.ToInt32(usedBuf);
            int neededSlots = checked(used + requests);
            BackBed(b, neededSlots);
            knownBedUsed = neededSlots;
        }
        vk.ComputeListBegin();
    }
}
