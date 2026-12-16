using System;
using System.Collections.Generic;
using System.Diagnostics;
using System.IO;
using System.IO.MemoryMappedFiles;
using System.Runtime.InteropServices;
using System.Threading.Tasks;
using MikeSurvival.Model;

namespace MikeSurvival.GpuCompute;

public sealed partial class GpuStageBCompute
{
    internal bool ExerciseMappedGeology { get; init; }

    // A patch has one 16-byte record per column, aligned to a 4x4 block.
    // Atlas pages end on record boundaries, even when an 8x8 patch straddles one.
    private sealed class ColumnAtlas
    {
        public const int PageSize = 64 * 1024 * 1024;
        private readonly List<byte[]> _pages;
        private readonly uint[] _flags;

        public ColumnAtlas(List<byte[]> pages, uint[] flags)
        {
            _pages = pages;
            _flags = flags;
        }

        public int Side(int cell) => SideOf(_flags[cell]);
        private static int SideOf(uint flag) => (flag >> 6) == 0 ? 1 : (flag & 32) == 0 ? 4 : 8;

        public float Value(int cell, int column, int component)
        {
            long address = ((_flags[cell] >> 6) - 1L)*256 + column*16 + component*4;
            return BitConverter.ToSingle(_pages[(int)(address/PageSize)], (int)(address%PageSize));
        }

        public static RefinedBedPatch? Read(in SampleView fields, int cell, float thickness)
        {
            uint flag=fields.Flags[cell];
            int side = SideOf(flag);
            if (side == 1) return null;
            long offset=((flag >> 6) - 1L)*256;
            var columns = new BedDeparture[side*side];
            double mean = 0;
            for (int j = 0; j < columns.Length; j++)
                mean += fields.Column(offset,j,1);
            mean /= columns.Length;
            // Distribute material gained since the last column update uniformly.
            // Removal takes the same fraction of the available store in each column.
            double fraction = mean > thickness ? thickness/mean : 1;
            bool varied = false;
            for (int j = 0; j < columns.Length; j++)
            {
                float rock = fields.Column(offset,j,0), soil = fields.Column(offset,j,1);
                if (!float.IsFinite(rock) || !float.IsFinite(soil) || soil < 0)
                    throw new InvalidOperationException("Invalid geological column stock.");
                double excess = (soil - mean) * fraction;
                columns[j] = new BedDeparture(Meter.Create(rock),Meter.Create(excess));
                varied |= rock != 0 || excess != 0;
            }
            return varied ? new RefinedBedPatch(side,columns) : null;
        }
    }

    private StageBSubBasinOutput PublishWatershed(StageBSubBasinInput input, PackedGrid grid, double baseM,
        float[] initial, float[] bed, float[] soil, float[] grain, float[] erod, float[] fracture,
        float[] discharge, uint[] flags, List<byte[]> columnPages, RockHistory history, StageBOutletResult[] outlets)
    {
        var domain = input.Basin;
        var atlas = new ColumnAtlas(columnPages,flags);
        int mouth = outlets.Length==1 ? outlets[0].Face.LogicalCell : -1;
        var outlet = DischargeM3PerSec.FromRunoff(StageBPhysicsConstants.FormativeRunoffRateMps,
            StageBPhysicsConstants.CellAreaM2 * Fraction.Of(domain.InBasinCellCount));
        Meter Surface(int k) => Meter.Create(baseM+bed[k]+soil[k]);
        var rocks = history.Finish(index => Surface(grid.Pack(index)));
        var diagnostics = InspectBed(input,grid,baseM,bed,soil,atlas);

        var packed = new StageBSubBasinOutput(domain,input.ValleyDatumAslMeters,outlet);
        packed.AttachGeologicalState(rocks,diagnostics,outlets:Array.AsReadOnly(outlets));
        SumExports(packed,outlets);
        var fields = new PublishedFields([initial,bed,soil,grain,erod,fracture,discharge],flags,columnPages,
            input.PublishPages,input.MapPublishedFields || ExerciseMappedGeology);
        packed.ReadPage = CreateReader(packed,baseM,mouth,grid.TilesX,grid.Directory,fields);
        if (input.PublishPages) return packed;
        var pages = new StageBL3Container[domain.InteriorL3Cells.Length];
        Parallel.For(0,pages.Length,i =>
        {
            var (ix,iz) = domain.InteriorL3Cells[i];
            pages[i] = packed.ReadPage(ix,iz,domain.Id);
        });
        var result = StageBL3Container.ReconstructSubBasinOutput(domain,input.ValleyDatumAslMeters,outlet,pages);
        result.AttachGeologicalState(rocks,diagnostics);
        return result;
    }

    // Keep the completed output separate from the solver stack. In particular
    // this delegate cannot retain the packed flags or temporary readback planes.
    private static Func<long,long,UnifiedSubBasinId,StageBL3Container> CreateReader(
        StageBSubBasinOutput packed,double baseM,int mouth,int tilesX,uint[] directory,PublishedFields fields)
    {
        var domain=packed.Basin;
        return Read;

        StageBL3Container Read(long ix, long iz, UnifiedSubBasinId owner)
        {
            if (owner != domain.Id)
                throw new ArgumentException("A watershed page cannot be reassigned to another outlet.", nameof(owner));
            const int side = StageBL3Container.SideL0, count = side*side;
            int x = checked((int)(ix-domain.OriginL3Ix)*side);
            int z = checked((int)(iz-domain.OriginL3Iz)*side);
            if (x<0 || z<0 || x>domain.GridWidth-side || z>domain.GridHeight-side)
                throw new InvalidOperationException($"Requested page ({ix},{iz}) outside the solved watershed.");
            using var samples = new SampleView(fields);
            var initial=samples.Plane(0);
            var bed=samples.Plane(1);
            var soil=samples.Plane(2);
            var grain=samples.Plane(3);
            var erod=samples.Plane(4);
            var fracture=samples.Plane(5);
            var discharge=samples.Plane(6);
            var height = new Meter[count];
            var stock = new Meter[count];
            var size = new Meter[count];
            var weakness = new Fraction[count];
            var material = new Fraction[count];
            var flow = new DischargeM3PerSec[count];
            var removal = new Meter[count];
            Dictionary<int,RefinedBedPatch>? detail = null;
            for (int j=0; j<count; ++j)
            {
                int logical = (z+j/side)*domain.GridWidth+x+j%side;
                int k = PackedGrid.Pack(logical,domain.GridWidth,tilesX,directory);
                if ((samples.Flags[k]&FlagInBasin)==0)
                    throw new InvalidOperationException($"Requested page ({ix},{iz}) outside the solved watershed.");
                height[j] = Meter.Create(baseM+bed[k]+soil[k]);
                stock[j] = Meter.Create(soil[k]);
                size[j] = Meter.Create(grain[k]);
                weakness[j] = Fraction.Of(fracture[k]);
                material[j] = Fraction.Of(erod[k]);
                flow[j] = logical == mouth ? packed.PourPointBankfullOutflow : DischargeM3PerSec.M3PerSec(discharge[k]);
                removal[j] = Meter.Max(Meter.Zero,Meter.Create(baseM+initial[k])-height[j]);
                if (ColumnAtlas.Read(samples,k,soil[k]) is { } patch)
                    (detail ??= new Dictionary<int,RefinedBedPatch>()).Add(j,patch);
            }
            var page = new StageBL3Container(ix,iz,owner,packed.ValleyDatumAslMeters,height,stock,
                size,material,weakness,flow,removal,Stopwatch.GetTimestamp());
            page.AttachSurface(detail == null ? RefinedBed.Empty : new RefinedBed(detail),
                packed.Rocks,packed.SedimentExportVolumesM3,packed.SedimentExportSizesMeters,packed.OutletResults);
            return page;
        }

    }

    private sealed class PublishedFields
    {
        public readonly int Count;
        public readonly float[][]? Planes;
        public readonly uint[]? Flags;
        public readonly List<byte[]>? Atlas;
        public readonly MemoryMappedViewAccessor? View;
        private readonly long _pressure;

        public PublishedFields(float[][] planes,uint[] flags,List<byte[]> atlas,bool publish,bool forceMap)
        {
            Count=flags.Length;
            long bytes=32L*Count;
            foreach (var page in atlas) bytes+=page.Length;
            if (!publish || (!forceMap && bytes<=Array.MaxLength))
            {
                Planes=planes;
                Flags=flags;
                Atlas=atlas;
                return;
            }

            using var file=TemporaryPublication.Open(bytes);
            foreach (var plane in planes)
                Write(MemoryMarshal.AsBytes(plane.AsSpan()));
            Write(MemoryMarshal.AsBytes(flags.AsSpan()));
            foreach (var page in atlas) Write(page);
            if (file.Position!=bytes) throw new InvalidDataException("Invalid geological plane lengths.");
            using var map=MemoryMappedFile.CreateFromFile(file,null,0,MemoryMappedFileAccess.Read,
                HandleInheritability.None,leaveOpen:true);
            View=map.CreateViewAccessor(0,bytes,MemoryMappedFileAccess.Read);
            GC.AddMemoryPressure(bytes);
            _pressure=bytes;

            void Write(ReadOnlySpan<byte> data)
            {
                while (!data.IsEmpty)
                {
                    int chunk=Math.Min(data.Length,ColumnAtlas.PageSize);
                    file.Write(data[..chunk]);
                    data=data[chunk..];
                }
            }
        }

        ~PublishedFields()
        {
            View?.Dispose();
            if (_pressure>0) GC.RemoveMemoryPressure(_pressure);
        }
    }

    // Spans borrow a single handle per 54 m page. Only the fully materialized,
    // unit-typed page escapes the scope of the reader.
    private readonly unsafe ref struct SampleView
    {
        private readonly PublishedFields _fields;
        private readonly byte* _start;
        public SampleView(PublishedFields fields)
        {
            _fields=fields;
            _start=null;
            if (fields.View is { } view)
            {
                byte* data=null;
                view.SafeMemoryMappedViewHandle.AcquirePointer(ref data);
                _start=data+view.PointerOffset;
            }
        }

        public void Dispose()
        {
            _fields.View?.SafeMemoryMappedViewHandle.ReleasePointer();
            GC.KeepAlive(_fields);
        }

        public ReadOnlySpan<uint> Flags => _start==null ? _fields.Flags :
            new ReadOnlySpan<uint>(_start+28L*_fields.Count,_fields.Count);

        public ReadOnlySpan<float> Plane(int field) => _start==null ? _fields.Planes![field] :
            new ReadOnlySpan<float>(_start+4L*field*_fields.Count,_fields.Count);

        public float Column(long offset,int column,int component)
        {
            const int page=ColumnAtlas.PageSize;
            long address=offset+column*16+component*4;
            if (_start==null)
                return BitConverter.ToSingle(_fields.Atlas![(int)(address/page)],(int)(address%page));
            address+=32L*_fields.Count;
            if (address>_fields.View!.Capacity-4)
                throw new InvalidDataException("Geological column outside the published atlas.");
            return *(float*)(_start+address);
        }
    }

    private StageBBedDiagnostics InspectBed(StageBSubBasinInput input, PackedGrid grid, double baseM,
        float[] bed, float[] soil, ColumnAtlas atlas)
    {
        var exterior = new Dictionary<int,double>();
        foreach (var face in input.Basin.OutletFaces)
            if (face.ControlAslMeters is Meter elevation)
                exterior.Add(face.LogicalCell,(elevation-input.ValleyDatumAslMeters).Meters().ToDisplayDouble()-baseM);
        double exposed=0, weather=0, deficit=0, parent=0;
        object gate = new();
        Parallel.For(0,(grid.Count+65535)/65536,new ParallelOptions { MaxDegreeOfParallelism=input.BackgroundPending!=null ? 2 : -1 },part =>
        {
            double raw=0, converted=0, adjusted=0, coarse=0;
            int end=Math.Min(grid.Count,(part+1)*65536);
            for (int k=part*65536;k<end;k++)
            {
                int side=atlas.Side(k);
                if (side==1) continue;
                int index=grid.Logical(k);
                if (index<0 || !grid.IsOwned(index)) continue;
                double low=bed[k];
                if (exterior.TryGetValue(index,out double external)) low=Math.Min(low,external);
                double externalFloor=low;
                for (int d=0;d<8;d++)
                {
                    int n=index+Dx8[d]+Dz8[d]*grid.Width;
                    if (grid.IsOwned(n)) low=Math.Min(low,bed[grid.Pack(n)]);
                }
                for (int j=0;j<side*side;j++)
                {
                    double rock=(double)bed[k]+atlas.Value(k,j,0);
                    double alteration=Math.Abs(atlas.Value(k,j,3));
                    coarse=Math.Max(coarse,low-rock-alteration);
                    if (rock>=bed[k]) continue;
                    double floor=externalFloor;
                    int stride=8/side, x=j%side*stride, z=j/side*stride;
                    // Inspect the one-sample ring on the common finest lattice.
                    for(int a=z-1;a<=z+stride;a++)
                    for(int b=x-1;b<=x+stride;b++)
                    {
                        if ((uint)(a-z)<stride && (uint)(b-x)<stride) continue;
                        int other=index+(a>>3)*grid.Width+(b>>3);
                        if (!grid.IsOwned(other)) continue;
                        int slot=grid.Pack(other), r=atlas.Side(slot);
                        int col=((a&7)*r/8)*r+(b&7)*r/8;
                        double level=bed[slot];
                        if (r>1) level+=atlas.Value(slot,col,0);
                        floor=Math.Min(floor,level);
                    }
                    adjusted=Math.Max(adjusted,floor-rock-alteration);
                    if (floor-rock>raw && (soil[k]==0 || atlas.Value(k,j,1)==0))
                    {
                        raw=floor-rock;
                        converted=alteration;
                    }
                }
            }
            lock (gate)
            {
                if (raw>exposed || raw==exposed && converted>weather)
                {
                    exposed=raw;
                    weather=converted;
                }
                deficit=Math.Max(deficit,adjusted);
                parent=Math.Max(parent,coarse);
            }
        });
        return new StageBBedDiagnostics(LastMaxFluvialUndershootMeters,Meter.Create(deficit),
            Meter.Create(weather),Meter.Create(parent));
    }
}
