using System;
using System.IO;
using System.Linq;
using System.Runtime.InteropServices;
using System.Threading;
using MikeSurvival.Model;

namespace MikeSurvival.GpuCompute;

public sealed partial class GpuWatershedCompute
{
    public static int QuantizeCacheHourMinutes(double hourOfDay)
        => Math.Clamp((int)Math.Round(hourOfDay*60.0),0,1439);

    private readonly record struct WatershedKey(int Seed,int Day,int Minute,RockiesWeatherOverride Weather);

    private static WatershedKey CacheKey(int seed,int day,double hour,RockiesWeatherOverride weather)
        => new(seed,day,QuantizeCacheHourMinutes(hour),weather);

    private static bool ReadKey(BinaryReader reader,WatershedKey key,out UnifiedSubBasinId id,out double seconds)
    {
        id=default;
        seconds=0;
        if (reader.ReadUInt32()!=DiskCacheMagic || reader.ReadInt32()!=DiskCacheVersion ||
            reader.ReadInt32()!=key.Seed || reader.ReadInt32()!=key.Day ||
            reader.ReadInt32()!=key.Minute || reader.ReadInt32()!=(int)key.Weather) return false;
        id=UnifiedSubBasinId.FromRaw(reader.ReadInt64());
        seconds=reader.ReadDouble();
        return id.IsValid && double.IsFinite(seconds) && seconds>=0 && seconds%60==0 &&
            seconds/60<long.MaxValue && reader.ReadInt64()==reader.BaseStream.Length;
    }

    private static bool InvalidCache(Exception e) => e is IOException or UnauthorizedAccessException
        or InvalidDataException or ArgumentException or OverflowException;

    public static bool TryReadWatershedKey(string path,int seed,int day,double hour,
        RockiesWeatherOverride weatherOverride,out UnifiedSubBasinId id,out double cachedWorldTimeSec)
    {
        id=default;
        cachedWorldTimeSec=0;
        if (!File.Exists(path)) return false;
        try
        {
            using var reader=new BinaryReader(File.OpenRead(path));
            return ReadKey(reader,CacheKey(seed,day,hour,weatherOverride),out id,out cachedWorldTimeSec);
        }
        catch (Exception e) when (InvalidCache(e)) { return false; }
    }

    // Span<byte> lengths are signed 32-bit, while a complete watershed
    // can exceed that limit even for a single dynamic plane.
    private static void WriteArray<T>(BinaryWriter writer,T[] values) where T:unmanaged
    {
        writer.Write(values.Length);
        for(int i=0;i<values.Length;i+=ChunkElements)
            writer.Write(MemoryMarshal.AsBytes(values.AsSpan(i,Math.Min(ChunkElements,values.Length-i))));
    }

    private static T[] ReadArray<T>(BinaryReader reader,long min,long max) where T:unmanaged
    {
        int n=reader.ReadInt32();
        if (n<min || n>max || n>Array.MaxLength ||
            (long)n*Marshal.SizeOf<T>()>reader.BaseStream.Length-reader.BaseStream.Position)
            throw new InvalidDataException("Water cache field has an invalid extent.");
        var data=new T[n];
        for(int i=0;i<n;i+=ChunkElements)
            reader.BaseStream.ReadExactly(MemoryMarshal.AsBytes(data.AsSpan(i,Math.Min(ChunkElements,n-i))));
        return data;
    }

    public bool SaveToDiskCache(string cachePath,int seed,int targetDayOfYear,
        double targetHourOfDay=8,RockiesWeatherOverride weatherOverride=RockiesWeatherOverride.Auto,
        double cachedWorldTimeSec=0,UnifiedSubBasinId? basinId=null)
    {
        if (string.IsNullOrWhiteSpace(cachePath) || !double.IsFinite(cachedWorldTimeSec) ||
            cachedWorldTimeSec<0 || cachedWorldTimeSec%60!=0) return false;
        var key=CacheKey(seed,targetDayOfYear,targetHourOfDay,weatherOverride);
        return RunOnGpuThread(() =>
        {
            var b=basinId.HasValue ?
                (_residentBasins.TryGetValue(basinId.Value,out var resident) ? resident : null) : _primaryBasin;
            if (b==null) return false;
            string temporary=cachePath+"."+Guid.NewGuid().ToString("N")+".tmp";
            try
            {
                var folder=Path.GetDirectoryName(cachePath);
                if (!string.IsNullOrEmpty(folder)) Directory.CreateDirectory(folder);
                using (var writer=new BinaryWriter(new FileStream(temporary,FileMode.CreateNew,
                    FileAccess.Write,FileShare.None,262144)))
                    WriteWatershed(writer,b,key,cachedWorldTimeSec);
                File.Move(temporary,cachePath,true);
                return true;
            }
            catch (Exception e) when (e is IOException or UnauthorizedAccessException)
            {
                Console.Error.WriteLine($"Could not save watershed {b.Descriptor.Id}. {e.Message}");
                try { File.Delete(temporary); }
                catch (Exception ex) when (ex is IOException or UnauthorizedAccessException)
                { Console.Error.WriteLine(ex.Message); }
                return false;
            }
        });
    }

    private void WriteWatershed(BinaryWriter writer,ResidentSubBasin b,WatershedKey key,double seconds)
    {
        var d=b.Descriptor;
        writer.Write(DiskCacheMagic);
        writer.Write(DiskCacheVersion);
        writer.Write(key.Seed);
        writer.Write(key.Day);
        writer.Write(key.Minute);
        writer.Write((int)key.Weather);
        writer.Write(d.Id.Value);
        writer.Write(seconds);
        long lengthOffset=writer.BaseStream.Position;
        writer.Write(0L);
        writer.Write(b.Width);
        writer.Write(b.Height);
        writer.Write(b.CellCount);
        writer.Write(d.InBasinCellCount);
        writer.Write(b.OriginX);
        writer.Write(b.OriginZ);
        writer.Write(d.CellSizeMeters.Meters().ToDisplayDouble());
        writer.Write(d.DrainageAreaM2.SquareMeters().ToDisplayDouble());
        writer.Write(d.TotalBankfullRunoffM3PerSec.CubicMetersPerSec().ToDisplayDouble());
        writer.Write(d.MinElevAslMeters.Meters().ToDisplayDouble());
        writer.Write(d.MaxElevAslMeters.Meters().ToDisplayDouble());
        writer.Write(d.PourPointElevAslMeters.Meters().ToDisplayDouble());
        writer.Write(d.OriginL3Ix);
        writer.Write(d.OriginL3Iz);
        writer.Write(d.MinL3Ix);
        writer.Write(d.MaxL3Ix);
        writer.Write(d.MinL3Iz);
        writer.Write(d.MaxL3Iz);
        writer.Write(d.PourPointL3Ix);
        writer.Write(d.PourPointL3Iz);
        writer.Write(d.PourPointCellX);
        writer.Write(d.PourPointCellZ);
        writer.Write(d.PublicationSector.HasValue);
        if (d.PublicationSector is { } sector)
        {
            writer.Write(sector.X);
            writer.Write(sector.Z);
        }
        writer.Write(d.OutletFaces.Count);
        foreach (var face in d.OutletFaces)
        {
            writer.Write(face.LogicalCell);
            writer.Write(face.StepX);
            writer.Write(face.StepZ);
            writer.Write(face.ControlAslMeters.HasValue);
            if (face.ControlAslMeters is Meter control)
            {
                writer.Write(control.Meters().ToDisplayDouble());
                writer.Write(face.ControlDistanceMeters.Meters().ToDisplayDouble());
            }
        }
        writer.Write(d.InteriorL3Cells.Length);
        foreach(var (x,z) in d.InteriorL3Cells) { writer.Write(x); writer.Write(z); }
        WriteArray(writer,b.Directory);
        WriteArray(writer,b.Profiles);
        WriteArray(writer,b.CpuStatics);
        writer.Write(b.CellCount);
        int stride=Marshal.SizeOf<GpuDynCell>();
        byte[] chunk=new byte[stride*Math.Min(ChunkElements,b.CellCount)];
        for(int i=0;i<b.CellCount;i+=ChunkElements)
        {
            var buffer=chunk.AsSpan(0,stride*Math.Min(ChunkElements,b.CellCount-i));
            _vk!.BufferGetData(b.BufDyn[b.CurrBuf]!, (ulong)i*(ulong)stride,buffer);
            writer.Write(buffer);
        }
        int lossBytes=LossBytes(b.CellCount);
        writer.Write(lossBytes);
        for(int pos=0;pos<lossBytes;)
        {
            var data=chunk.AsSpan(0,Math.Min(chunk.Length,lossBytes-pos));
            _vk!.BufferGetData(b.BufLoss!,(ulong)pos,data);
            writer.Write(data);
            pos+=data.Length;
        }
        WriteArray(writer,_vk!.BufferGetData(b.BufTileFlags!,0,4UL*(ulong)b.TileCount));
        ulong bedCountOffset=12UL*(ulong)b.CellCount;
        uint patches=BitConverter.ToUInt32(_vk.BufferGetData(b.BufBedDelta!,bedCountOffset,4));
        if (patches>b.BedCapacity) throw new InvalidOperationException("Invalid mobile bed count.");
        int bedBytes=checked((int)(bedCountOffset+4+64UL*patches));
        writer.Write(bedBytes);
        for (int pos=0;pos<bedBytes;)
        {
            var data=chunk.AsSpan(0,Math.Min(chunk.Length,bedBytes-pos));
            _vk.BufferGetData(b.BufBedDelta!,(ulong)pos,data);
            writer.Write(data);
            pos+=data.Length;
        }
        int activeCells = b.ActiveCellsCount;
        if ((uint)activeCells > (uint)b.CellCapacity || (b.Sparse && activeCells > b.CommittedCells))
            throw new InvalidOperationException("Invalid adaptive surface cell count.");
        writer.Write(activeCells);
        long dirBytes = 4L * b.CellCount;
        for (long pos = 0; pos < dirBytes;)
        {
            var data = chunk.AsSpan(0, (int)Math.Min(chunk.Length, dirBytes - pos));
            _vk.BufferGetData(b.BufDir[b.ActiveBank]!, (ulong)pos, data);
            writer.Write(data);
            pos += data.Length;
        }
        long cellBytes = (long)AmrCellBytes * activeCells;
        for (long pos = 0; pos < cellBytes;)
        {
            var data = chunk.AsSpan(0, (int)Math.Min(chunk.Length, cellBytes - pos));
            _vk.BufferGetData(b.BufCells[b.ActiveBank]!, AmrCellBytes + (ulong)pos, data);
            writer.Write(data);
            pos += data.Length;
        }
        long end = writer.BaseStream.Position;
        writer.BaseStream.Position = lengthOffset;
        writer.Write(end);
    }

    public bool TryLoadFromDiskCache(string cachePath,int seed,int targetDayOfYear,
        Meter focusX,Meter focusZ,out UnifiedSubBasinDescriptor? descriptor,
        bool clearOthers=true,double targetHourOfDay=8,
        RockiesWeatherOverride weatherOverride=RockiesWeatherOverride.Auto)
        => TryLoadFromDiskCache(cachePath,seed,targetDayOfYear,targetHourOfDay,weatherOverride,
            focusX,focusZ,out descriptor,out _,clearOthers);

    public bool TryLoadFromDiskCache(string cachePath,int seed,int targetDayOfYear,
        double targetHourOfDay,RockiesWeatherOverride weatherOverride,Meter focusX,Meter focusZ,
        out UnifiedSubBasinDescriptor? descriptor,out double cachedWorldTimeSec,bool clearOthers=true)
        => RestoreCache(cachePath,CacheKey(seed,targetDayOfYear,targetHourOfDay,weatherOverride),
            (focusX,focusZ),clearOthers,out descriptor,out cachedWorldTimeSec);

    public bool TryLoadAdditionalFromDiskCache(string cachePath,int seed,int targetDayOfYear,
        double targetHourOfDay,RockiesWeatherOverride weatherOverride,
        out UnifiedSubBasinDescriptor? descriptor,out double cachedWorldTimeSec)
        => RestoreCache(cachePath,CacheKey(seed,targetDayOfYear,targetHourOfDay,weatherOverride),
            null,false,out descriptor,out cachedWorldTimeSec);

    /// <summary>Restore only the exact zero-minute domain requested by the live scheduler.</summary>
    public bool TryLoadInitialWatershed(string path,int seed,int day,double hour,
        RockiesWeatherOverride weather,UnifiedSubBasinDescriptor requested)
    {
        ArgumentNullException.ThrowIfNull(requested);
        return RestoreCache(path,CacheKey(seed,day,hour,weather),null,false,out _,out _,requested);
    }

    private bool RestoreCache(string path,WatershedKey key,(Meter X,Meter Z)? focus,bool clear,
        out UnifiedSubBasinDescriptor? descriptor,out double cachedWorldTimeSec,
        UnifiedSubBasinDescriptor? requested=null)
    {
        UnifiedSubBasinDescriptor? loaded=null;
        double seconds=0;
        bool success=File.Exists(path) && RunOnGpuThread(() =>
        {
            try
            {
                using var reader=new BinaryReader(new FileStream(path,FileMode.Open,FileAccess.Read,FileShare.Read|FileShare.Delete,262144));
                if (!ReadKey(reader,key,out var id,out seconds)) return false;
                if (requested!=null && (id!=requested.Id || seconds!=0)) return false;
                loaded=ReadWatershed(reader,id,seconds,focus,clear,requested);
                return loaded!=null;
            }
            catch (Exception e) when (InvalidCache(e)) { return false; }
        });
        descriptor=loaded;
        cachedWorldTimeSec=success ? seconds : 0;
        return success;
    }

    private static (WetSnapshot Wet, long DirOffset, long CellsOffset) ReadCachedWet(
        BinaryReader r, int w, int h, int[] directory, GpuStaticCell[] statics, long owned, long maxRangeCells, byte[] chunk)
    {
        int activeCells = r.ReadInt32();
        long maxCells = Math.Min(16L * owned, Math.Min(MaxDirCellId, maxRangeCells));
        var stream = r.BaseStream;
        long dirOffset = stream.Position;
        int cells = statics.Length;
        long dirBytes = 4L * cells;
        long cellBytes = (long)AmrCellBytes * activeCells;
        if (activeCells < 0 || activeCells > maxCells || stream.Length - dirOffset != dirBytes + cellBytes)
            throw new InvalidDataException("Invalid adaptive surface pool extent.");

        var dir = new uint[cells];
        for (int i = 0; i < cells; i += ChunkElements)
            stream.ReadExactly(MemoryMarshal.AsBytes(dir.AsSpan(i, Math.Min(ChunkElements, cells - i))));

        int pitch = directory.Length == 0 ? 0 : (w + 26) / 27;
        int[]? origins = null;
        if (directory.Length != 0)
        {
            origins = new int[cells / 729];
            for (int tile = 0; tile < directory.Length; tile++)
            {
                if (directory[tile] > 0)
                    origins[(directory[tile] - 1) / 729] = 27 * ((tile / pitch) * w + tile % pitch);
            }
        }

        int PackCoord(int px, int pz)
        {
            if ((uint)px >= (uint)w || (uint)pz >= (uint)h) return -1;
            if (directory.Length == 0) return pz * w + px;
            int entry = directory[(pz / 27) * pitch + (px / 27)];
            return entry == 0 ? -1 : entry - 1 + (pz % 27) * 27 + (px % 27);
        }

        int LogicalOf(int pi)
        {
            if (origins == null) return pi;
            int rem = pi % 729;
            return origins[pi / 729] + (rem / 27) * w + (rem % 27);
        }

        ulong[] seen = activeCells == 0 ? [] : new ulong[(activeCells + 64) / 64];
        bool Claim(uint cellId)
        {
            int word = (int)(cellId >> 6);
            ulong bit = 1UL << (int)(cellId & 63u);
            if ((seen[word] & bit) != 0UL) return false;
            seen[word] |= bit;
            return true;
        }

        for (int pi = 0; pi < cells; pi++)
        {
            uint entry = dir[pi];
            if (entry == 0u) continue;
            if ((statics[pi].PackedBioFlags & 0x01000000u) == 0u)
                throw new InvalidDataException("Out-of-basin parent owns active surface cells.");
            uint lvl = entry >> 29;
            uint reserved = (entry >> 26) & 7u;
            uint baseId = entry & 0x03ffffffu;
            if (lvl > 5u || reserved != 0u || baseId == 0u)
                throw new InvalidDataException("Invalid AMR directory entry.");
            uint subCount = lvl == 0u ? 16u : (lvl == 1u ? 4u : 1u);
            if ((long)baseId + subCount - 1L > activeCells)
                throw new InvalidDataException("AMR directory cell range exceeds active cell count.");

            if (lvl <= 2u)
            {
                for (uint k = 0u; k < subCount; k++)
                {
                    if (!Claim(baseId + k))
                        throw new InvalidDataException("Overlapping AMR cell allocation.");
                }
            }
            else
            {
                int logical = LogicalOf(pi);
                int px = logical % w, pz = logical / w;
                int block = 1 << (int)(lvl - 2u);
                int ox = px & ~(block - 1), oz = pz & ~(block - 1);
                if (ox + block > w || oz + block > h)
                    throw new InvalidDataException("AMR supercell exceeds watershed bounds.");
                if (px == ox && pz == oz)
                {
                    if (!Claim(baseId))
                        throw new InvalidDataException("Overlapping AMR supercell allocation.");
                    for (int dz = 0; dz < block; dz++)
                    for (int dx = 0; dx < block; dx++)
                    {
                        int pq = PackCoord(ox + dx, oz + dz);
                        if (pq < 0 || (statics[pq].PackedBioFlags & 0x01000000u) == 0u || dir[pq] != entry)
                            throw new InvalidDataException("Inconsistent AMR supercell membership.");
                    }
                }
                else
                {
                    int po = PackCoord(ox, oz);
                    if (po < 0 || dir[po] != entry)
                        throw new InvalidDataException("Orphaned AMR supercell parent.");
                }
            }
        }

        // Validate exact 2:1 spatial balance on adjacent active parents.
        for (int pi = 0; pi < cells; pi++)
        {
            uint entry = dir[pi];
            if (entry == 0u) continue;
            int lvl = (int)(entry >> 29);
            int logical = LogicalOf(pi);
            int px = logical % w, pz = logical / w;
            if (px + 1 < w)
            {
                int pe = PackCoord(px + 1, pz);
                if (pe >= 0 && dir[pe] != 0u)
                {
                    uint ee = dir[pe];
                    if (Math.Abs(lvl - (int)(ee >> 29)) > 1)
                        throw new InvalidDataException("AMR directory violates 2:1 spatial balance.");
                }
            }
            if (pz + 1 < h)
            {
                int ps = PackCoord(px, pz + 1);
                if (ps >= 0 && dir[ps] != 0u)
                {
                    uint es = dir[ps];
                    if (Math.Abs(lvl - (int)(es >> 29)) > 1)
                        throw new InvalidDataException("AMR directory violates 2:1 spatial balance.");
                }
            }
        }

        long cellsOffset = dirOffset + dirBytes;
        var wet = new WetSnapshot(cells, activeCells)
        {
            StreamUpload = (gpu, b) =>
            {
                var vk = gpu._vk!;
                for (int i = 0; i < dir.Length; i += ChunkElements)
                {
                    int count = Math.Min(ChunkElements, dir.Length - i);
                    vk.BufferUpdate(b.BufDir[0]!, 4UL * (ulong)i, MemoryMarshal.AsBytes(dir.AsSpan(i, count)));
                }
                if (cellBytes > 0)
                {
                    stream.Position = cellsOffset;
                    for (long pos = 0; pos < cellBytes;)
                    {
                        var data = chunk.AsSpan(0, (int)Math.Min(chunk.Length, cellBytes - pos));
                        stream.ReadExactly(data);
                        vk.BufferUpdate(b.BufCells[0]!, AmrCellBytes + (ulong)pos, data);
                        pos += data.Length;
                    }
                }
            }
        };
        return (wet, dirOffset, cellsOffset);
    }

    private UnifiedSubBasinDescriptor? ReadWatershed(BinaryReader r,UnifiedSubBasinId id,double seconds,
        (Meter X,Meter Z)? focus,bool clear,UnifiedSubBasinDescriptor? requested)
    {
        double Scalar()
        {
            double value=r.ReadDouble();
            if (!double.IsFinite(value)) throw new InvalidDataException("Nonfinite water cache field.");
            return value;
        }
        int w=r.ReadInt32(), h=r.ReadInt32(), cells=r.ReadInt32();
        long owned=r.ReadInt64();
        if (w<=0 || h<=0 || (long)w*h>int.MaxValue || cells<1 || cells>w*h ||
            owned<1 || owned>cells || cells>_vk!.MaxStorageBufferRange/Marshal.SizeOf<GpuDynCell>()) return null;
        Meter ox=Meter.Create(Scalar()), oz=Meter.Create(Scalar()), dx=Meter.Create(Scalar());
        var area=AreaM2.SquareMeters(Scalar());
        var runoff=DischargeM3PerSec.M3PerSec(Scalar());
        Meter min=Meter.Create(Scalar()), max=Meter.Create(Scalar()), pour=Meter.Create(Scalar());
        long originX=r.ReadInt64(),originZ=r.ReadInt64();
        long minX=r.ReadInt64(),maxX=r.ReadInt64(),minZ=r.ReadInt64(),maxZ=r.ReadInt64();
        long pourX=r.ReadInt64(),pourZ=r.ReadInt64();
        int x=r.ReadInt32(), z=r.ReadInt32();
        (long X,long Z)? sector = r.ReadBoolean() ? (r.ReadInt64(),r.ReadInt64()) : null;
        if (dx!=WorldGrid.L0Meters || (uint)x>=w || (uint)z>=h || max<min) return null;
        int faceCount=r.ReadInt32();
        if ((uint)faceCount>cells || 13L*faceCount>r.BaseStream.Length-r.BaseStream.Position) return null;
        var faces=new UnifiedOutletFace[faceCount];
        for (int i=0;i<faceCount;i++)
        {
            int logical=r.ReadInt32(), sx=r.ReadInt32(), sz=r.ReadInt32();
            if ((uint)logical>=w*h || (i>0 && logical<=faces[i-1].LogicalCell)) return null;
            bool controlled=r.ReadBoolean();
            faces[i]=new UnifiedOutletFace(logical,sx,sz,controlled ? Meter.Create(Scalar()) : null,
                controlled ? Meter.Create(Scalar()) : Meter.Zero);
        }
        int pages=r.ReadInt32();
        int pitch=checked((w+26)/27), pageRows=checked((h+26)/27);
        if (pages<0 || pages>(long)pitch*pageRows || pages*16L>r.BaseStream.Length-r.BaseStream.Position)
            return null;
        var land=new (long Ix,long Iz)[pages];
        for(int i=0;i<pages;++i) land[i]=(r.ReadInt64(),r.ReadInt64());
        var directory=ReadArray<int>(r,0,(long)pitch*pageRows);
        VerifyDirectory(w,h,cells,directory);
        if (directory.Length!=0)
        {
            var expected=UnifiedSubBasinId.FromPourPoint(pourX,pourZ);
            if (sector is { } owner &&
                (WorldGrid.ParentCoord(pourX,WorldGrid.LevelsL7ToL3)!=owner.X || WorldGrid.ParentCoord(pourZ,WorldGrid.LevelsL7ToL3)!=owner.Z)) return null;
            if (pages*729L!=cells || owned!=cells || id!=expected) return null;
            for(int i=0;i<pages;++i)
            {
                long column=land[i].Ix-originX,row=land[i].Iz-originZ;
                if ((ulong)column>=(ulong)(w/27) || (ulong)row>=(ulong)(h/27) ||
                    directory[row*pitch+column]!=i*729+1) return null;
            }
        }
        // A single laboratory outfall may be distributed or have a free drop.
        var single=faces.Length==1 ? faces[0] : default;
        var descriptor=new UnifiedSubBasinDescriptor(id,ox,oz,w,h,dx,area,area,owned,
            x,z,min,max,pour,
            minX,maxX,minZ,maxZ,originX,originZ,land,pourX,pourZ,runoff,
            outflowCells:faces.Length==1 ? [single.LogicalCell] : null,
            outletControlAslMeters:single.ControlAslMeters,outletControlDistanceMeters:single.ControlDistanceMeters,
            outletStepX:single.StepX,outletStepZ:single.StepZ,publicationSector:sector,
            outletFaces:faces.Length==1 ? null : faces);
        if (requested is { } target &&
            (target.PublicationSector!=sector || target.GridWidth!=w || target.GridHeight!=h ||
             target.OriginXMeters!=ox || target.OriginZMeters!=oz || target.CellSizeMeters!=dx ||
             target.OriginL3Ix!=originX || target.OriginL3Iz!=originZ || target.InBasinCellCount!=owned ||
             target.PourPointL3Ix!=pourX || target.PourPointL3Iz!=pourZ ||
             target.PourPointCellX!=x || target.PourPointCellZ!=z ||
             !target.OutletFaces.SequenceEqual(faces) ||
             !target.InteriorL3Cells.AsSpan().SequenceEqual(land))) return null;
        if (focus is { } point)
        {
            if (sector is { } publisher &&
                (WorldGrid.WorldToCoordLong(WorldGridLevel.L7,point.X)!=publisher.X ||
                 WorldGrid.WorldToCoordLong(WorldGridLevel.L7,point.Z)!=publisher.Z)) return null;
            if (!descriptor.TryWorldToCell(point.X,point.Z,out int fx,out int fz)) return null;
            if (directory.Length!=0 && directory[fz/27*pitch+fx/27]==0) return null;
        }
        // Only the ranked hydraulic relief table must fit a device descriptor.
        // The full CPU profile has one offset plus up to 193 words per cell.
        var profiles=ReadArray<uint>(r,1,194L*cells);
        var statics=ReadArray<GpuStaticCell>(r,cells,cells);
        int Pack(int logical)
        {
            if (directory.Length==0) return logical;
            int col=logical%w,row=logical/w;
            int entry=directory[row/27*pitch+col/27];
            return entry==0 ? -1 : entry-1+row%27*27+col%27;
        }
        foreach (var face in faces)
        {
            int pi=Pack(face.LogicalCell);
            if (pi<0 || (statics[pi].PackedBioFlags&0x03000000u)!=0x03000000u) return null;
            int neighbor=face.ReceiverCell(w,h);
            if (neighbor<0) continue;
            int next=Pack(neighbor);
            if (next>=0 && (statics[next].PackedBioFlags&0x01000000u)!=0) return null;
        }
        ChannelHypsometry.Validate(profiles,statics);
        int stride=Marshal.SizeOf<GpuDynCell>();
        long dynamicBytes=(long)stride*cells;
        if (r.ReadInt32()!=cells || dynamicBytes>r.BaseStream.Length-r.BaseStream.Position) return null;
        long dynamicOffset=r.BaseStream.Position;
        r.BaseStream.Position+=dynamicBytes;
        int lossBytes=LossBytes(cells);
        if (r.ReadInt32()!=lossBytes || lossBytes>r.BaseStream.Length-r.BaseStream.Position) return null;
        long lossPosition=r.BaseStream.Position;
        r.BaseStream.Position+=lossBytes;
        long tileBytes=4L*((w+15)/16)*((h+15)/16);
        byte[] tiles=ReadArray<byte>(r,tileBytes,tileBytes);
        long bedHeader=12L*cells+4;
        int bedLength=r.ReadInt32();
        long bedOffset=r.BaseStream.Position;
        if (bedLength<bedHeader || bedLength>bedHeader+64L*owned || bedLength>Array.MaxLength ||
            bedLength>r.BaseStream.Length-bedOffset) return null;
        r.BaseStream.Position=bedOffset+12L*cells;
        int slots=r.ReadInt32();
        if (slots<0 || bedHeader+64L*slots!=bedLength) return null;
        byte[] chunk=new byte[stride*Math.Min(ChunkElements,cells)];
        var seen=new bool[slots+1];
        int markedOutlets=0;
        r.BaseStream.Position=bedOffset+8L*cells;
        for(int i=0;i<cells;)
        {
            int count=Math.Min(chunk.Length/4,cells-i);
            var data=chunk.AsSpan(0,4*count);
            r.BaseStream.ReadExactly(data);
            foreach (var slot in MemoryMarshal.Cast<byte,int>(data))
            {
                uint flags=statics[i++].PackedBioFlags;
                if ((flags&0x02000000u)!=0) markedOutlets++;
                bool valid=(flags&0x01000000u)!=0;
                if (slot==0) continue;
                if (!valid || (uint)slot>slots || seen[slot]) return null;
                seen[slot]=true;
            }
        }
        if (markedOutlets!=faceCount || Array.IndexOf(seen,false,1)>=0) return null;
        r.BaseStream.Position = bedOffset + bedLength;
        long maxRangeCells = (long)(_vk.MaxStorageBufferRange & ~3u) / (long)AmrCellBytes - 1;
        var (wet, dirOffset, cellsOffset) = ReadCachedWet(r, w, h, directory, statics, owned, maxRangeCells, chunk);
        PublishedImage? image = null;
        byte[]? bed = null;
        long wetBytes = 4L * cells + (long)AmrCellBytes * wet.ActiveCells;
        if (MapPublication(cells, bedLength, wetBytes))
            image = new PublishedImage((FileStream)r.BaseStream, dynamicOffset, bedOffset, bedLength, slots,
                dirOffset, cellsOffset, wet.ActiveCells);
        else
        {
            bed = new byte[bedLength];
            r.BaseStream.Position = bedOffset;
            r.BaseStream.ReadExactly(bed);
        }

        // Delay eviction until the entire input and its address maps are valid.
        if (clear) FreeAllBasinsOnWorker();
        else
        {
            RemoveResidentBasinOnWorker(id);
            _pages.Remove(id);
        }
        var state = CreateResidentBasinBuffersOnWorker(descriptor, statics, null, tiles, profiles, bed, wet, directory, image: image);
        try
        {
            r.BaseStream.Position = lossPosition;
            for (int pos = 0; pos < lossBytes;)
            {
                var data = chunk.AsSpan(0, Math.Min(chunk.Length, lossBytes - pos));
                r.BaseStream.ReadExactly(data);
                _vk.BufferUpdate(state.BufLoss!, (ulong)pos, data);
                pos += data.Length;
            }
            r.BaseStream.Position = dynamicOffset;
            if (image != null) state.Published = MappedSnapshot(state, image, wet.ActiveCells);
            else for (long pos=0;pos<dynamicBytes;)
            {
                var data=chunk.AsSpan(0,(int)Math.Min(chunk.Length,dynamicBytes-pos));
                r.BaseStream.ReadExactly(data);
                foreach (var bank in state.BufDyn)
                    _vk.BufferUpdate(bank!,(ulong)pos,data);
                pos+=data.Length;
            }
        }
        catch
        {
            FreeSingleBasinOnWorker(state);
            throw;
        }
        state.LastCanonicalMinute=(long)(seconds/60);
        _residentBasins[id]=state;
        _residentIdSet[id]=1;
        if (focus!=null || _primaryBasin==null)
        {
            _primaryBasin=state;
            _publishedActiveDescriptor=descriptor;
            Volatile.Write(ref _primaryTotalTileCount,state.TileCount);
        }
        RecalcVramStatsOnWorker();
        if (clear)
        {
            _snapshots=Array.Empty<BasinSnapshot>();
            _liveView=null;
            _climateSummary=null;
        }
        return descriptor;
    }
}
