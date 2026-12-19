using System;
using System.IO;
using System.IO.MemoryMappedFiles;
using System.Runtime.InteropServices;
using System.Threading;

namespace MikeSurvival.GpuCompute;

public sealed partial class GpuWatershedCompute
{
    internal bool ExerciseMappedPublication { get; init; }

    private bool MapPublication(int cells, long bedBytes, long wetBytes) =>
        ExerciseMappedPublication
        || (long)Marshal.SizeOf<GpuDynCell>() * cells + bedBytes + wetBytes > Array.MaxLength;

    // Each publication owns a separate, immutable view. A saved checkpoint
    // can be atomically replaced while readers retain its original file.
    private sealed class MappedSnapshotFile
    {
        private readonly MemoryMappedViewAccessor _view;
        public readonly long Dynamic, Bed, Dir, Cells, MappedBytes;
        public readonly int BedBytes, BedSlots;
        private long _pressure;
        private int _disposed;

        public MappedSnapshotFile(
            FileStream file,
            long dynamicOffset,
            long bedOffset,
            int bedBytes,
            int bedSlots,
            long dirOffset,
            long cellsOffset)
        {
            Dynamic = dynamicOffset;
            Bed = bedOffset;
            Dir = dirOffset;
            Cells = cellsOffset;
            BedBytes = bedBytes;
            BedSlots = bedSlots;
            using var map = MemoryMappedFile.CreateFromFile(
                file,
                null,
                0,
                MemoryMappedFileAccess.Read,
                HandleInheritability.None,
                leaveOpen: true);
            _view = map.CreateViewAccessor(0, 0, MemoryMappedFileAccess.Read);
            long pressure = _view.Capacity;
            MappedBytes = pressure;
            if (pressure > 0)
            {
                GC.AddMemoryPressure(pressure);
                _pressure = pressure;
            }
        }

        internal void DisposeUnpublished()
        {
            Release(disposing: true);
            GC.SuppressFinalize(this);
        }

        ~MappedSnapshotFile() => Release(disposing: false);

        private void Release(bool disposing)
        {
            if (Interlocked.Exchange(ref _disposed, 1) != 0)
                return;
            // During finalization, SafeMemoryMappedViewHandle cleans up its OS handle via its own
            // CriticalFinalizerObject finalizer; skip touching the managed _view wrapper.
            if (disposing)
                _view.Dispose();
            long pressure = Interlocked.Exchange(ref _pressure, 0);
            if (pressure > 0)
                GC.RemoveMemoryPressure(pressure);
        }

        public T Value<T>(long position) where T : unmanaged
        {
            _view.Read(position, out T item);
            GC.KeepAlive(this);
            return item;
        }

        public unsafe void Read(long position, Span<byte> data)
        {
            if (position < 0 || position > _view.Capacity - data.Length)
                throw new InvalidDataException();
            byte* start = null;
            var handle = _view.SafeMemoryMappedViewHandle;
            handle.AcquirePointer(ref start);
            try
            {
                new ReadOnlySpan<byte>(start + _view.PointerOffset + position, data.Length).CopyTo(data);
            }
            finally
            {
                handle.ReleasePointer();
                GC.KeepAlive(this);
            }
        }

        public void Restore(
            GpuWatershedCompute gpu,
            long start,
            long length,
            VulkanComputeDevice.GpuBuffer target,
            ulong targetOffset = 0UL)
        {
            if (length <= 0)
                return;
            byte[] bytes = new byte[Math.Min(TransferBytes, length)];
            for (long pos = 0; pos < length;)
            {
                var data = bytes.AsSpan(0, (int)Math.Min(length - pos, bytes.Length));
                Read(start + pos, data);
                gpu._vk!.BufferUpdate(target, targetOffset + (ulong)pos, data);
                pos += data.Length;
            }
        }

        // A visitor is synchronous. No writable handle escapes the mapping.
        public unsafe void VisitBed(BedViewVisitor visit)
        {
            byte* start = null;
            var handle = _view.SafeMemoryMappedViewHandle;
            handle.AcquirePointer(ref start);
            try
            {
                visit(new ReadOnlySpan<byte>(start + _view.PointerOffset + Bed, BedBytes));
            }
            finally
            {
                handle.ReleasePointer();
                GC.KeepAlive(this);
            }
        }
    }

    private delegate void BedViewVisitor(ReadOnlySpan<byte> bytes);

    private const int TransferBytes = 8 << 20;

    private BasinSnapshot ReadBasinSnapshot(ResidentSubBasin b)
    {
        int activeCells = Volatile.Read(ref b.ActiveCellsCount);
        int committedCells = Volatile.Read(ref b.CommittedCells);
        if ((uint)activeCells > (uint)b.CellCapacity || (b.Sparse && activeCells > committedCells))
            throw new InvalidOperationException("Adaptive surface cells exceed allocated storage.");

        int changedSlots = BitConverter.ToInt32(
            _vk!.BufferGetData(b.BufBedDelta!, (ulong)BedDeltaLayout.SlotCountByteOffset(b.CellCount), 4UL));
        if ((uint)changedSlots > (uint)b.CommittedBed)
            throw new InvalidOperationException("Uncommitted mobile bed state.");

        int bedBytes = checked((int)BedDeltaLayout.TotalBytes(b.CellCount, changedSlots));
        long dynBytes = (long)Marshal.SizeOf<GpuDynCell>() * b.CellCount;
        long dirBytes = 4L * b.CellCount;
        long cellBytes = (long)AdaptiveCellBytes * activeCells;
        if (!MapPublication(b.CellCount, bedBytes, dirBytes + cellBytes))
        {
            byte[] bedPool = _vk.BufferGetData(b.BufBedDelta!, 0UL, (ulong)bedBytes);
            return new BasinSnapshot(b, ReadDynamic(b), bedPool, ReadWetPool(b));
        }

        long dirOffset = dynBytes + bedBytes;
        long cellsOffset = dirOffset + dirBytes;
        using var file = TemporaryPublication.Open(cellsOffset + cellBytes);
        using var map = MemoryMappedFile.CreateFromFile(
            file,
            null,
            0,
            MemoryMappedFileAccess.ReadWrite,
            HandleInheritability.None,
            leaveOpen: true);
        using var view = map.CreateViewAccessor(0, 0, MemoryMappedFileAccess.ReadWrite);
        try
        {
            Transfer(view, 0, dynBytes, b.BufDyn[b.CurrBuf]!);
            Transfer(view, dynBytes, bedBytes, b.BufBedDelta!);
            Transfer(view, dirOffset, dirBytes, b.BufCellDirectory[b.ActiveBank]!);
            if (cellBytes > 0)
                Transfer(view, cellsOffset, cellBytes, b.BufCells[b.ActiveBank]!, AdaptiveCellBytes);
            var image = new MappedSnapshotFile(file, 0, dynBytes, bedBytes, changedSlots, dirOffset, cellsOffset);
            return MappedSnapshot(b, image, activeCells);
        }
        finally
        {
            // Only shared read-only views consume these temporary bytes. Unmap the writer handle
            // directly so MemoryMappedViewAccessor.Dispose() does not force a durable multi-GB flush.
            view.SafeMemoryMappedViewHandle.Dispose();
        }

        unsafe void Transfer(
            MemoryMappedViewAccessor writerView,
            long start,
            long length,
            VulkanComputeDevice.GpuBuffer source,
            ulong sourceOffset = 0UL)
        {
            byte* address = null;
            var handle = writerView.SafeMemoryMappedViewHandle;
            handle.AcquirePointer(ref address);
            try
            {
                for (long pos = 0; pos < length;)
                {
                    var data = new Span<byte>(
                        address + writerView.PointerOffset + start + pos,
                        (int)Math.Min(length - pos, TransferBytes));
                    _vk.BufferGetData(source, sourceOffset + (ulong)pos, data);
                    pos += data.Length;
                }
            }
            finally
            {
                handle.ReleasePointer();
            }
        }
    }

    private static BasinSnapshot MappedSnapshot(ResidentSubBasin b, MappedSnapshotFile image, int activeCells)
    {
        var wet = new WetSnapshot(activeCells)
        {
            StreamUpload = (gpu, state) =>
            {
                image.Restore(gpu, image.Dir, 4L * state.CellCount, state.BufCellDirectory[0]!);
                if (activeCells > 0)
                    image.Restore(gpu, image.Cells, (long)AdaptiveCellBytes * activeCells, state.BufCells[0]!, AdaptiveCellBytes);
            }
        };
        return new BasinSnapshot(b, [], [], wet, Image: image);
    }
}
