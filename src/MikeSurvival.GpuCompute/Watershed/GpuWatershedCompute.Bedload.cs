using System;
using System.Runtime.InteropServices;
using System.Threading;
using MikeSurvival.Model;

namespace MikeSurvival.GpuCompute;

public sealed partial class GpuWatershedCompute
{
    private static float FineChange(BasinSnapshot snap, int parentIndex, int subcellIndex)
    {
        if (snap.Window?.Offset(snap.Basin.ToGridIndex(parentIndex), snap.Basin.Width) is int offset)
            return BitConverter.ToSingle(snap.Window.Bytes, offset + LiveWindowLayout.BedSubcellBaseByteOffset + 4 * subcellIndex);
        int slot = snap.BedPatchSlot(parentIndex);
        return snap.BedPatchSubcellMeters(slot, subcellIndex);
    }

    private static float InterpolateBed(BasinSnapshot[] snapshots, double xMeters, double zMeters, double cellSizeMeters)
    {
        float sum = 0f, weight = 0f;
        foreach (var snap in snapshots)
        {
            var b = snap.Basin;
            double gx = (xMeters - b.OriginX) * 4.0 / cellSizeMeters - 0.5;
            double gz = (zMeters - b.OriginZ) * 4.0 / cellSizeMeters - 0.5;
            if (gx <= -1.0 || gz <= -1.0 || gx >= 4 * b.Width || gz >= 4 * b.Height)
                continue;
            int ix = (int)Math.Floor(gx), iz = (int)Math.Floor(gz);
            float tx = (float)(gx - ix), tz = (float)(gz - iz);
            for (int corner = 0; corner < 4; corner++)
            {
                int cx = ix + (corner & 1), cz = iz + (corner >> 1);
                if ((uint)cx >= (uint)(4 * b.Width) || (uint)cz >= (uint)(4 * b.Height))
                    continue;
                float area = ((corner & 1) == 0 ? 1f - tx : tx) * (corner < 2 ? 1f - tz : tz);
                if (area <= 0f)
                    continue;
                int parentIndex = b.ToPublishedStorageIndex((cz >> 2) * b.Width + (cx >> 2));
                if (parentIndex < 0 || (b.CpuStatics[parentIndex].PackedBioFlags & InBasinFlagBit) == 0u)
                    continue;
                sum += area * FineChange(snap, parentIndex, (cz & 3) * 4 + (cx & 3));
                weight += area;
            }
        }
        return weight > 0f ? sum / weight : 0f;
    }

    public bool TryReadBedChanges(Meter xMeters, Meter zMeters, Span<Meter> changesMeters)
    {
        if (changesMeters.Length != 16)
            throw new ArgumentException("Provide a 4 by 4 bed grid.", nameof(changesMeters));
        changesMeters.Clear();

        BasinSnapshot[] snapshots = _snapshots;
        if (!AreSnapshotsCurrent(snapshots))
            return false;

        foreach (var snap in snapshots)
        {
            var b = snap.Basin;
            if (!b.Descriptor.TryWorldToCell(xMeters, zMeters, out int x, out int z))
                continue;
            int parentIndex = b.ToPublishedStorageIndex(z * b.Width + x);
            if (parentIndex < 0 || (b.CpuStatics[parentIndex].PackedBioFlags & InBasinFlagBit) == 0u)
                continue;
            for (int k = 0; k < 16; k++)
                changesMeters[k] = Meter.Create(FineChange(snap, parentIndex, k));
            Thread.MemoryBarrier();
            if (!AreSnapshotsCurrent(snapshots))
            {
                changesMeters.Clear();
                return false;
            }
            return true;
        }
        return false;
    }

    public bool TrySampleMeanBedDeltaMeters(Meter xMeters, Meter zMeters, out Meter changeMeters)
    {
        changeMeters = Meter.Zero;
        BasinSnapshot[] snapshots = _snapshots;
        if (!AreSnapshotsCurrent(snapshots))
            return false;

        foreach (var snap in snapshots)
        {
            var b = snap.Basin;
            if (!b.Descriptor.TryWorldToCell(xMeters, zMeters, out int x, out int z))
                continue;
            int parentIndex = b.ToPublishedStorageIndex(z * b.Width + x);
            if (parentIndex < 0 || (b.CpuStatics[parentIndex].PackedBioFlags & InBasinFlagBit) == 0u)
                continue;
            float meanDelta = snap.BedMeanMeters(parentIndex);
            Thread.MemoryBarrier();
            if (!AreSnapshotsCurrent(snapshots))
                return false;
            changeMeters = Meter.Create(meanDelta);
            return true;
        }
        return false;
    }

    // Stress-compacted bedload pass using the donor/gather lists enrolled during SurfaceFlow Continuity.
    private void RecordBedload(ResidentSubBasin basin)
    {
        var vk = _vk!;
        var bedSet = basin.BedloadDescriptor(basin.ActiveBank);
        vk.BindPipeline(_pipelineBedload[(int)BedloadPhase.Donor]!);
        vk.BindDescriptorSet(bedSet);
        vk.DispatchIndirect(basin.BufAdaptiveCtrl!, BedDonorDispOffset);
        vk.ComputeListAddBarrier();

        vk.BindPipeline(_pipelineBedload[(int)BedloadPhase.GatherAndExner]!);
        vk.BindDescriptorSet(bedSet);
        vk.DispatchIndirect(basin.BufAdaptiveCtrl!, BedGatherDispOffset);
        vk.ComputeListAddBarrier(afterIndirect: true);
    }

    /// <summary>
    /// Bounds-checked view over one watershed's five-section mobile-bed SSBO snapshot.
    /// Valid only for the duration of a synchronous <see cref="VisitBedDeltaSnapshots"/> callback.
    /// </summary>
    public readonly ref struct BedReadView
    {
        private readonly ReadOnlySpan<uint> _words;

        public ReadOnlySpan<byte> Span { get; }
        public int CellCount { get; }

        public BedReadView(ReadOnlySpan<byte> bytes, int cellCount)
        {
            Span = bytes;
            CellCount = cellCount;
            _words = MemoryMarshal.Cast<byte, uint>(bytes);
        }

        /// <summary>
        /// Reads the 16 raw IEEE-754 float bit words for the persistent 4x4 subcell bed patch
        /// belonging to <paramref name="storageIndex"/>. Returns <c>false</c> when the parent
        /// has no mobile-bed patch (slot == 0) or if the backing snapshot buffer is out of bounds.
        /// </summary>
        public bool TryReadCellBedElevationBits(int storageIndex, out ReadOnlySpan<uint> subcellBits)
        {
            if ((uint)storageIndex >= (uint)CellCount)
            {
                subcellBits = default;
                return false;
            }
            int slotWordIndex = BedDeltaLayout.PatchSlotWordIndex(CellCount, storageIndex);
            if ((uint)slotWordIndex >= (uint)_words.Length)
            {
                subcellBits = default;
                return false;
            }
            uint slot = _words[slotWordIndex];
            if (slot == 0u)
            {
                subcellBits = default;
                return false;
            }
            long patchStart = 3L * CellCount + 1L + 16L * ((long)slot - 1L);
            if (patchStart < 0L || patchStart + 16L > _words.Length)
            {
                subcellBits = default;
                return false;
            }
            subcellBits = _words.Slice((int)patchStart, 16);
            return true;
        }
    }

    public delegate void BedSnapshotVisitor(
        UnifiedSubBasinId id,
        Meter originXMeters,
        Meter originZMeters,
        int width,
        int height,
        int count,
        Func<int, int> toStorageIndex,
        BedReadView view);

    /// <summary>The borrowed bed pool is valid only during the synchronous visit.</summary>
    public void VisitBedDeltaSnapshots(BedSnapshotVisitor visitor)
    {
        ArgumentNullException.ThrowIfNull(visitor);
        foreach (var snap in _snapshots)
        {
            var b = snap.Basin;
            void Visit(ReadOnlySpan<byte> bytes) => visitor(
                b.Descriptor.Id,
                Meter.Create(b.OriginX),
                Meter.Create(b.OriginZ),
                b.Width,
                b.Height,
                b.CellCount,
                b.ToPublishedStorageIndex,
                new BedReadView(bytes, b.CellCount));
            if (snap.Image != null)
                snap.Image.VisitBed(Visit);
            else
                Visit(snap.BedDelta);
        }
    }
}
