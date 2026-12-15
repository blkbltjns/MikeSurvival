using System;
using System.IO;
using System.IO.MemoryMappedFiles;
using System.Runtime.InteropServices;

namespace MikeSurvival.GpuCompute;

public sealed partial class GpuWatershedCompute
{
    internal bool ExerciseMappedPublication { get; init; }
    private bool MapPublication(int cells,long bedBytes,long wetBytes) =>
        ExerciseMappedPublication || (long)Marshal.SizeOf<GpuDynCell>()*cells+bedBytes+wetBytes>Array.MaxLength;

    // Each publication owns a separate, immutable view. A saved checkpoint
    // can be atomically replaced while readers retain its original file.
    private sealed class PublishedImage
    {
        private readonly MemoryMappedViewAccessor _view;
        public readonly long Dynamic, Bed, Dir, Cells;
        public readonly int BedBytes, BedSlots, ActiveCells;
        private readonly long _pressure;

        public PublishedImage(FileStream file, long dynamicOffset, long bedOffset, int bedBytes,
            int bedSlots, long dirOffset, long cellsOffset, int activeCells)
        {
            Dynamic = dynamicOffset;
            Bed = bedOffset;
            Dir = dirOffset;
            Cells = cellsOffset;
            BedBytes = bedBytes;
            BedSlots = bedSlots;
            ActiveCells = activeCells;
            using var map = MemoryMappedFile.CreateFromFile(file, null, 0, MemoryMappedFileAccess.Read,
                HandleInheritability.None, leaveOpen: true);
            _view = map.CreateViewAccessor(0, 0, MemoryMappedFileAccess.Read);
            _pressure = _view.Capacity;
            GC.AddMemoryPressure(_pressure);
        }

        ~PublishedImage()
        {
            _view?.Dispose();
            if (_pressure > 0) GC.RemoveMemoryPressure(_pressure);
        }

        public T Value<T>(long position) where T : unmanaged
        {
            _view.Read(position, out T item);
            GC.KeepAlive(this);
            return item;
        }

        public unsafe void Read(long position, Span<byte> data)
        {
            if (position < 0 || position > _view.Capacity - data.Length) throw new InvalidDataException();
            byte* start = null;
            var handle = _view.SafeMemoryMappedViewHandle;
            handle.AcquirePointer(ref start);
            try { new ReadOnlySpan<byte>(start + _view.PointerOffset + position, data.Length).CopyTo(data); }
            finally { handle.ReleasePointer(); GC.KeepAlive(this); }
        }

        public void Restore(GpuWatershedCompute gpu, ResidentSubBasin b, long start, long length,
            VulkanComputeDevice.GpuBuffer target, ulong targetOffset = 0UL)
        {
            _ = b;
            if (length <= 0) return;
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
            finally { handle.ReleasePointer(); GC.KeepAlive(this); }
        }
    }

    private delegate void BedViewVisitor(ReadOnlySpan<byte> bytes);

    private const int TransferBytes = 8 << 20;

    private BasinSnapshot ReadBasinSnapshot(ResidentSubBasin b)
    {
        int activeCells = b.ActiveCellsCount;
        if ((uint)activeCells > (uint)b.CellCapacity || (b.Sparse && activeCells > b.CommittedCells))
            throw new InvalidOperationException("Adaptive surface cells exceed allocated storage.");
        int changed = BitConverter.ToInt32(_vk!.BufferGetData(b.BufBedDelta!, 12UL * (ulong)b.CellCount, 4));
        if ((uint)changed > b.CommittedBed) throw new InvalidOperationException("Uncommitted bed state.");
        int bedBytes = checked(12 * b.CellCount + 4 + 64 * changed);
        long dynBytes = (long)Marshal.SizeOf<GpuDynCell>() * b.CellCount;
        long dirBytes = 4L * b.CellCount;
        long cellBytes = (long)AmrCellBytes * activeCells;
        if (!MapPublication(b.CellCount, bedBytes, dirBytes + cellBytes))
            return new(b, ReadDynamic(b), ReadBedPool(b), ReadWetPool(b));

        long dirOffset = dynBytes + bedBytes;
        long cellsOffset = dirOffset + dirBytes;
        using var file = TemporaryPublication.Open(cellsOffset + cellBytes);
        using var map = MemoryMappedFile.CreateFromFile(file, null, 0, MemoryMappedFileAccess.ReadWrite,
            HandleInheritability.None, leaveOpen: true);
        using var view = map.CreateViewAccessor(0, 0, MemoryMappedFileAccess.ReadWrite);
        try
        {
            Transfer(view, 0, dynBytes, b.BufDyn[b.CurrBuf]!);
            Transfer(view, dynBytes, bedBytes, b.BufBedDelta!);
            Transfer(view, dirOffset, dirBytes, b.BufDir[b.ActiveBank]!);
            if (cellBytes > 0)
                Transfer(view, cellsOffset, cellBytes, b.BufCells[b.ActiveBank]!, AmrCellBytes);
            var image = new PublishedImage(file, 0, dynBytes, bedBytes, changed, dirOffset, cellsOffset, activeCells);
            return MappedSnapshot(b, image, activeCells);
        }
        finally
        {
            // Only shared views consume these temporary bytes. Unmap the writer
            // directly so disposing it does not force a durable multi-GB flush.
            view.SafeMemoryMappedViewHandle.Dispose();
        }

        unsafe void Transfer(MemoryMappedViewAccessor view, long start, long length,
            VulkanComputeDevice.GpuBuffer source, ulong sourceOffset = 0UL)
        {
            byte* address = null;
            var handle = view.SafeMemoryMappedViewHandle;
            handle.AcquirePointer(ref address);
            try
            {
                for (long pos = 0; pos < length;)
                {
                    var data = new Span<byte>(address + view.PointerOffset + start + pos, (int)Math.Min(length - pos, TransferBytes));
                    _vk.BufferGetData(source, sourceOffset + (ulong)pos, data);
                    pos += data.Length;
                }
            }
            finally { handle.ReleasePointer(); }
        }
    }

    private static BasinSnapshot MappedSnapshot(ResidentSubBasin b, PublishedImage image, int activeCells)
    {
        var wet = new WetSnapshot(b.CellCount, activeCells)
        {
            StreamUpload = (gpu, state) =>
            {
                image.Restore(gpu, state, image.Dir, 4L * state.CellCount, state.BufDir[0]!);
                if (activeCells > 0)
                    image.Restore(gpu, state, image.Cells, (long)AmrCellBytes * activeCells, state.BufCells[0]!, AmrCellBytes);
            }
        };
        return new(b, [], [], wet, Image: image);
    }
}

