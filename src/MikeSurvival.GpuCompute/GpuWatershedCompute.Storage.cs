using System;
using System.IO;
using System.Runtime.InteropServices;
using MikeSurvival.Model;

namespace MikeSurvival.GpuCompute;

public sealed partial class GpuWatershedCompute
{
    private sealed partial class ResidentSubBasin
    {
        public int[] Directory = Array.Empty<int>();
        private int[] _origins = Array.Empty<int>();
        private int PageColumns => (Width + 26) / 27;
        public int West, North, East, South;

        public void InitializeDirectory(int[] directory)
        {
            East = Width;
            South = Height;
            if (Descriptor.PublicationSector is { } owner)
            {
                int Edge(long sector,long origin) =>
                    checked((int)((WorldGrid.FirstDescendantCoord(sector,WorldGrid.LevelsL7ToL3)-origin)*WorldGrid.Cells2mPerL3));
                West = Math.Max(0,Edge(owner.X,Descriptor.OriginL3Ix));
                North = Math.Max(0,Edge(owner.Z,Descriptor.OriginL3Iz));
                East = Math.Min(Width,Edge(owner.X+1,Descriptor.OriginL3Ix));
                South = Math.Min(Height,Edge(owner.Z+1,Descriptor.OriginL3Iz));
            }
            Directory = directory;
            VerifyDirectory(Width,Height,CellCount,directory);
            if (directory.Length==0) return;
            _origins = new int[CellCount/729];
            for (int i=0; i<directory.Length; i++)
                if (directory[i]>0)
                    _origins[(directory[i]-1)/729] = 27*((i/PageColumns)*Width+i%PageColumns);
        }

        public int Pack(int logical)
        {
            if ((uint)logical >= Width*Height) return -1;
            if (Directory.Length==0) return logical;
            int x=logical%Width, z=logical/Width;
            int entry = Directory[(z/27)*PageColumns + x/27];
            return entry==0 ? -1 : entry-1+(z%27)*27+x%27;
        }

        // Restrict world queries, never the physical stencil.
        public int PublishPack(int logical)
        {
            int x=logical%Width,z=logical/Width;
            return x<West || z<North || x>=East || z>=South ? -1 : Pack(logical);
        }

        public int Logical(int packed)
        {
            if (Directory.Length==0) return packed;
            return _origins[packed/729]+(packed%729/27)*Width+packed%27;
        }

        public int WetBankWords;

        public int[] PageTable()
        {
            int pageCount = Directory.Length == 0 ? 0 : CellCount / 729;
            int[] data = new int[4 + Directory.Length + pageCount];
            data[0] = CellCount;
            data[1] = Directory.Length == 0 ? 0 : PageColumns;
            data[2] = WetBankWords;
            data[3] = BedCapacity;
            Directory.CopyTo(data, 4);
            if (pageCount > 0)
            {
                int pitch = PageColumns;
                for (int tile = 0; tile < Directory.Length; tile++)
                {
                    int entry = Directory[tile];
                    if (entry > 0)
                    {
                        int pageIdx = (entry - 1) / 729;
                        int tx = tile % pitch;
                        int tz = tile / pitch;
                        data[4 + Directory.Length + pageIdx] = (tz << 16) | tx;
                    }
                }
            }
            return data;
        }
    }

    private static void VerifyDirectory(int w,int h,int count,int[] directory)
    {
        if (w<=0 || h<=0 || count<=0 || (long)w*h>int.MaxValue) throw new InvalidDataException("Invalid drainage size.");
        if (directory.Length==0 && count==w*h) return;
        if (count%729!=0 || directory.Length!=((w+26)/27)*((h+26)/27))
            throw new InvalidDataException("Inconsistent page count.");
        var visited=new bool[count/729];
        int pages=0;
        int pitch=(w+26)/27;
        for(int tile=0;tile<directory.Length;tile++)
        {
            int entry=directory[tile];
            if(entry==0) continue;
            if(tile%pitch>=w/27 || tile/pitch>=h/27)
                throw new InvalidDataException("Partial drainage page.");
            int offset=entry-1;
            if ((uint)offset>=count || offset%729!=0 || visited[offset/729])
                throw new InvalidDataException("Invalid page address.");
            visited[offset/729]=true;
            pages++;
        }
        if(pages!=visited.Length) throw new InvalidDataException("Unmapped drainage page.");
    }

    private const int ChunkElements = 1<<19;

    private GpuDynCell[] ReadDynamic(ResidentSubBasin b)
    {
        var cells = new GpuDynCell[b.CellCount];
        for(int i=0; i<cells.Length; i+=ChunkElements)
            _vk!.BufferGetData(b.BufDyn[b.CurrBuf]!, (ulong)i*(ulong)Marshal.SizeOf<GpuDynCell>(),
                MemoryMarshal.AsBytes(cells.AsSpan(i,Math.Min(cells.Length-i,ChunkElements))));
        return cells;
    }

    private VulkanComputeDevice.GpuBuffer CreateArray<T>(T[] values,bool preferHost=false) where T : unmanaged
    {
        var vk=_vk!;
        ulong stride=(ulong)Marshal.SizeOf<T>();
        ulong bytes=stride*(ulong)values.Length;
        if (bytes>vk.MaxStorageBufferRange) throw new InvalidOperationException($"Field requires {bytes} bytes. Device limit {vk.MaxStorageBufferRange}.");
        var buffer=vk.CreateStorageBuffer(bytes,preferHost:preferHost);
        try
        {
            for(int i=0; i<values.Length; i+=ChunkElements)
                vk.BufferUpdate(buffer, stride*(ulong)i,
                    MemoryMarshal.AsBytes(values.AsSpan(i,Math.Min(values.Length-i,ChunkElements))));
            return buffer;
        }
        catch
        {
            vk.FreeBuffer(buffer);
            throw;
        }
    }

    private VulkanComputeDevice.GpuBuffer Pool(ulong bytes, ulong header, byte[]? snapshot,bool preferHost=false)
    {
        if (snapshot!=null && (ulong)snapshot.Length>bytes) throw new InvalidDataException("Pool exceeds GPU capacity.");
        if (bytes>_vk!.MaxStorageBufferRange) throw new InvalidOperationException($"Field requires {bytes} bytes. Device limit {_vk.MaxStorageBufferRange}.");
        var buffer=_vk.CreateStorageBuffer(bytes,snapshot,preferHost:preferHost);
        if (snapshot==null) _vk.BufferClear(buffer,0,header);
        return buffer;
    }
}
