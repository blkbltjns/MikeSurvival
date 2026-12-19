using System;
using System.IO;
using System.Runtime.InteropServices;
using MikeSurvival.Model;

namespace MikeSurvival.GpuCompute;

public sealed partial class GpuWatershedCompute
{
    private const int PageSideParents = 27;
    private const int PageCellCount = PageSideParents * PageSideParents; // 729

    private readonly struct PageDirectory
    {
        public readonly int Width;
        public readonly int Height;
        public readonly int CellCount;
        public readonly int PageColumns;
        public readonly int[] Entries;
        private readonly int[] _pageOrigins;

        public PageDirectory(int width, int height, int cellCount, int[] directory)
        {
            VerifyDirectory(width, height, cellCount, directory);
            Width = width;
            Height = height;
            CellCount = cellCount;
            Entries = directory;
            PageColumns = directory.Length == 0 ? 0 : checked((int)(((long)width + (PageSideParents - 1)) / PageSideParents));
            if (directory.Length == 0)
            {
                _pageOrigins = Array.Empty<int>();
                return;
            }
            _pageOrigins = new int[cellCount / PageCellCount];
            for (int tile = 0; tile < directory.Length; tile++)
            {
                int entry = directory[tile];
                if (entry > 0)
                    _pageOrigins[(entry - 1) / PageCellCount] = PageSideParents * ((tile / PageColumns) * width + tile % PageColumns);
            }
        }

        public int ToStorageIndex(int gridIndex)
        {
            if ((uint)gridIndex >= (uint)(Width * Height))
                return -1;
            if (Entries.Length == 0)
                return gridIndex;
            int x = gridIndex % Width;
            int z = gridIndex / Width;
            int entry = Entries[(z / PageSideParents) * PageColumns + x / PageSideParents];
            return entry == 0 ? -1 : entry - 1 + (z % PageSideParents) * PageSideParents + (x % PageSideParents);
        }

        public int ToStorageIndex(int x, int z)
        {
            if ((uint)x >= (uint)Width || (uint)z >= (uint)Height)
                return -1;
            if (Entries.Length == 0)
                return z * Width + x;
            int entry = Entries[(z / PageSideParents) * PageColumns + x / PageSideParents];
            return entry == 0 ? -1 : entry - 1 + (z % PageSideParents) * PageSideParents + (x % PageSideParents);
        }

        public int ToGridIndex(int storageIndex)
        {
            if (Entries.Length == 0)
                return storageIndex;
            int rem = storageIndex % PageCellCount;
            return _pageOrigins[storageIndex / PageCellCount] + (rem / PageSideParents) * Width + (rem % PageSideParents);
        }

        public int[] BuildGpuPageTable(int bedCapacity)
        {
            int pageCount = Entries.Length == 0 ? 0 : CellCount / PageCellCount;
            int[] data = new int[4 + Entries.Length + pageCount];
            data[0] = CellCount;
            data[1] = Entries.Length == 0 ? 0 : PageColumns;
            data[2] = Entries.Length;
            data[3] = bedCapacity;
            Entries.CopyTo(data, 4);
            if (pageCount > 0)
            {
                int pitch = PageColumns;
                for (int tile = 0; tile < Entries.Length; tile++)
                {
                    int entry = Entries[tile];
                    if (entry > 0)
                    {
                        int pageIdx = (entry - 1) / PageCellCount;
                        int tx = tile % pitch;
                        int tz = tile / pitch;
                        data[4 + Entries.Length + pageIdx] = (tz << 16) | tx;
                    }
                }
            }
            return data;
        }
    }

    private sealed partial class ResidentSubBasin
    {
        public PageDirectory Pages;
        public int[] Directory => Pages.Entries;
        public int West, North, East, South;

        public void InitializeDirectory(int[] directory)
        {
            East = Width;
            South = Height;
            if (Descriptor.PublicationSector is { } owner)
            {
                int Edge(long sector, long origin) =>
                    checked((int)((WorldGrid.FirstDescendantCoord(sector, WorldGrid.LevelsL7ToL3) - origin) * WorldGrid.L0PerL3Axis));
                West = Math.Max(0, Edge(owner.X, Descriptor.OriginL3Ix));
                North = Math.Max(0, Edge(owner.Z, Descriptor.OriginL3Iz));
                East = Math.Min(Width, Edge(owner.X + 1, Descriptor.OriginL3Ix));
                South = Math.Min(Height, Edge(owner.Z + 1, Descriptor.OriginL3Iz));
            }
            Pages = new PageDirectory(Width, Height, CellCount, directory);
        }

        public int ToStorageIndex(int gridIndex) => Pages.ToStorageIndex(gridIndex);

        // Restrict world queries to the owned publication sector, never the physical stencil.
        public int ToPublishedStorageIndex(int gridIndex)
        {
            int x = gridIndex % Width;
            int z = gridIndex / Width;
            return x < West || z < North || x >= East || z >= South ? -1 : Pages.ToStorageIndex(x, z);
        }

        public int ToGridIndex(int storageIndex) => Pages.ToGridIndex(storageIndex);

        public int[] PageTable() => Pages.BuildGpuPageTable(BedCapacity);
    }

    private static void VerifyDirectory(int width, int height, int cellCount, int[] directory)
    {
        if (width <= 0 || height <= 0 || cellCount <= 0 || (long)width * height > int.MaxValue)
            throw new InvalidDataException("Invalid drainage size.");
        if (directory.Length == 0 && cellCount == width * height)
            return;

        long pageColsLong = ((long)width + (PageSideParents - 1)) / PageSideParents;
        long pageRowsLong = ((long)height + (PageSideParents - 1)) / PageSideParents;
        if (pageColsLong > ushort.MaxValue || pageRowsLong > ushort.MaxValue)
            throw new InvalidDataException("Drainage page grid exceeds 16-bit page coordinates.");
        if (cellCount % PageCellCount != 0 || directory.Length != pageColsLong * pageRowsLong)
            throw new InvalidDataException("Inconsistent page count.");

        int pageCols = (int)pageColsLong;
        var visited = new bool[cellCount / PageCellCount];
        int mappedPages = 0;
        for (int tile = 0; tile < directory.Length; tile++)
        {
            int entry = directory[tile];
            if (entry == 0)
                continue;
            if (tile % pageCols >= width / PageSideParents || tile / pageCols >= height / PageSideParents)
                throw new InvalidDataException("Partial drainage page.");
            int offset = entry - 1;
            if ((uint)offset >= (uint)cellCount || offset % PageCellCount != 0 || visited[offset / PageCellCount])
                throw new InvalidDataException("Invalid page address.");
            visited[offset / PageCellCount] = true;
            mappedPages++;
        }
        if (mappedPages != visited.Length)
            throw new InvalidDataException("Unmapped drainage page.");
    }

    private const int ChunkElements = 1 << 19;

    private GpuDynCell[] ReadDynamic(ResidentSubBasin b)
    {
        var cells = new GpuDynCell[b.CellCount];
        for (int i = 0; i < cells.Length; i += ChunkElements)
        {
            _vk!.BufferGetData(
                b.BufDyn[b.CurrBuf]!,
                (ulong)i * (ulong)Marshal.SizeOf<GpuDynCell>(),
                MemoryMarshal.AsBytes(cells.AsSpan(i, Math.Min(cells.Length - i, ChunkElements))));
        }
        return cells;
    }

    private VulkanComputeDevice.GpuBuffer CreateArray<T>(T[] values, bool preferHost = false) where T : unmanaged
    {
        var vk = _vk!;
        ulong stride = (ulong)Marshal.SizeOf<T>();
        ulong bytes = stride * (ulong)values.Length;
        if (bytes > vk.MaxStorageBufferRangeBytes)
            throw new InvalidOperationException($"Field requires {bytes} bytes. Device limit {vk.MaxStorageBufferRangeBytes}.");
        var buffer = vk.CreateStorageBuffer(bytes, preferHost: preferHost);
        try
        {
            for (int i = 0; i < values.Length; i += ChunkElements)
            {
                vk.BufferUpdate(
                    buffer,
                    stride * (ulong)i,
                    MemoryMarshal.AsBytes(values.AsSpan(i, Math.Min(values.Length - i, ChunkElements))));
            }
            return buffer;
        }
        catch
        {
            vk.FreeBuffer(buffer);
            throw;
        }
    }

    private VulkanComputeDevice.GpuBuffer CreateClearedStorageBuffer(ulong sizeBytes, ulong clearBytes, bool preferHost = false)
    {
        var vk = _vk!;
        if (sizeBytes > vk.MaxStorageBufferRangeBytes)
            throw new InvalidOperationException($"Field requires {sizeBytes} bytes. Device limit {vk.MaxStorageBufferRangeBytes}.");
        var buffer = vk.CreateStorageBuffer(sizeBytes, preferHost: preferHost);
        try
        {
            if (clearBytes > 0UL)
                vk.BufferClear(buffer, 0UL, clearBytes);
            return buffer;
        }
        catch
        {
            vk.FreeBuffer(buffer);
            throw;
        }
    }
}
