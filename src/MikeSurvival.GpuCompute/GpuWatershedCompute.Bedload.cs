using System;
using MikeSurvival.Model;

namespace MikeSurvival.GpuCompute;

public sealed partial class GpuWatershedCompute : IMobileBedSource
{
    // Float planes for bulk displacement and ice, followed by one slot
    // index per parent, the allocated count, then persistent 4x4 changes.
    private byte[] ReadBedPool(ResidentSubBasin b)
    {
        uint used = BitConverter.ToUInt32(_vk!.BufferGetData(b.BufBedDelta!,12UL*(ulong)b.CellCount,4),0);
        if (used > b.BedCapacity) throw new InvalidOperationException("Mobile bed exceeds allocated storage.");
        return _vk.BufferGetData(b.BufBedDelta!,0,12UL*(ulong)b.CellCount+4+64UL*used);
    }

    private static float FineChange(BasinSnapshot snap,int i,int k)
    {
        if (snap.Window?.Offset(snap.Basin.Logical(i),snap.Basin.Width) is int offset)
            return BitConverter.ToSingle(snap.Window.Bytes,offset+4*(10+k));
        int n=snap.Basin.CellCount;
        int slot=snap.BedIndex(2*n+i);
        return slot==0 ? 0 : snap.Bed(3*n+1+16*(slot-1)+k);
    }

    private static float InterpolateBed(BasinSnapshot[] snapshots,double x,double z,double dx)
    {
        float sum=0, weight=0;
        foreach (var snap in snapshots)
        {
            var b=snap.Basin;
            double gx=(x-b.OriginX)*4/dx-0.5, gz=(z-b.OriginZ)*4/dx-0.5;
            if(gx<=-1 || gz<=-1 || gx>=4*b.Width || gz>=4*b.Height) continue;
            int ix=(int)Math.Floor(gx), iz=(int)Math.Floor(gz);
            float tx=(float)(gx-ix), tz=(float)(gz-iz);
            for(int corner=0;corner<4;corner++)
            {
                int cx=ix+(corner&1),cz=iz+(corner>>1);
                if((uint)cx>=4*b.Width || (uint)cz>=4*b.Height) continue;
                int i = b.PublishPack((cz>>2)*b.Width+(cx>>2));
                if(i < 0 || (b.CpuStatics[i].PackedBioFlags&0x01000000u)==0) continue;
                float area=((corner&1)==0 ? 1-tx : tx)*(corner<2 ? 1-tz : tz);
                sum+=area*FineChange(snap,i,(cz&3)*4+(cx&3));
                weight+=area;
            }
        }
        return weight>0 ? sum/weight : 0;
    }

    public bool TryReadBedChanges(Meter xMeters,Meter zMeters,Span<Meter> changesMeters)
    {
        if(changesMeters.Length!=16) throw new ArgumentException("Provide a 4 by 4 bed grid.");
        changesMeters.Clear();
        foreach (var snap in _snapshots)
        {
            var b=snap.Basin;
            if(!b.Descriptor.TryWorldToCell(xMeters,zMeters,out int x,out int z)) continue;
            int i = b.PublishPack(z*b.Width+x);
            if(i < 0 || (b.CpuStatics[i].PackedBioFlags&0x01000000u)==0) continue;
            for(int k=0;k<16;k++) changesMeters[k]=Meter.Create(FineChange(snap,i,k));
            return true;
        }
        return false;
    }

    public bool TrySampleMeanBedDeltaMeters(Meter xMeters,Meter zMeters,out Meter changeMeters)
    {
        changeMeters=Meter.Zero;
        foreach(var snap in _snapshots)
        {
            var b=snap.Basin;
            if(!b.Descriptor.TryWorldToCell(xMeters,zMeters,out int x,out int z)) continue;
            int i = b.PublishPack(z*b.Width+x);
            if(i < 0 || (b.CpuStatics[i].PackedBioFlags&0x01000000u)==0) continue;
            changeMeters=Meter.Create(snap.Bed(i));
            return true;
        }
        return false;
    }

    private readonly VulkanComputeDevice.GpuComputePipeline?[] _plBed = new VulkanComputeDevice.GpuComputePipeline?[2];

    // Stress-compacted bedload pass using the donor/gather lists enrolled during SWE Continuity.
    private void RecordBedload(ResidentSubBasin basin, ReadOnlySpan<uint> pushConstants)
    {
        var vk = _vk!;
        var bedSet = basin.UsBed[basin.ActiveBank]!;
        ReadOnlySpan<byte> pc = System.Runtime.InteropServices.MemoryMarshal.AsBytes(pushConstants);
        vk.BindPipeline(_plBed[0]!);
        vk.BindDescriptorSet(bedSet);
        vk.PushConstants(pc);
        vk.DispatchIndirect(basin.BufAmrCtrl!, AmrBedDonorDispOffset);
        vk.ComputeListAddBarrier();

        vk.BindPipeline(_plBed[1]!);
        vk.BindDescriptorSet(bedSet);
        vk.PushConstants(pc);
        vk.DispatchIndirect(basin.BufAmrCtrl!, AmrBedGatherDispOffset);
        vk.ComputeListAddBarrier(afterIndirect: true);
    }

    public bool TrySampleColumn(Meter xMeters, Meter zMeters, out Meter deltaMeters, out Meter? stageAslMeters,
        out Fraction saturationFrac, out SpeedMps speedMps, out Fraction dirXFrac, out Fraction dirZFrac)
        => ReadColumn(_snapshots,xMeters,zMeters,out deltaMeters,out stageAslMeters,out saturationFrac,
            out speedMps,out dirXFrac,out dirZFrac);

    private static bool ReadColumn(BasinSnapshot[] snapshots,Meter xMeters, Meter zMeters, out Meter deltaMeters, out Meter? stageAslMeters,
        out Fraction saturationFrac, out SpeedMps speedMps, out Fraction dirXFrac, out Fraction dirZFrac)
    {
        bool found = SampleResident(snapshots,xMeters,zMeters,out var cell,fine:true);
        deltaMeters = Meter.Create(cell.BedDelta);
        stageAslMeters = cell.WetWeight > 0 ? Meter.Create(cell.Stage / cell.WetWeight) : null;
        saturationFrac = Fraction.Of(cell.Saturation);
        speedMps = SpeedMps.Mps(Fraction.Of(cell.Speed));
        dirXFrac = Fraction.Of(cell.X);
        dirZFrac = Fraction.Of(cell.Z);
        return found;
    }

    public bool TrySampleBedDeltaMeters(Meter xMeters, Meter zMeters, out Meter deltaMeters)
    {
        bool found = SampleResident(_snapshots,xMeters,zMeters,out var cell,bedOnly: true);
        deltaMeters = Meter.Create(cell.BedDelta);
        return found;
    }

    public readonly ref struct BedReadView(ReadOnlySpan<byte> bytes)
    {
        public ReadOnlySpan<byte> Span { get; }=bytes;
    }

    public delegate void BedSnapshotVisitor(UnifiedSubBasinId id,Meter x,Meter z,int width,int height,
        int count,Func<int,int> pack,BedReadView view);

    /// <summary>The borrowed bed pool is valid only during the synchronous visit.</summary>
    public void VisitBedDeltaSnapshots(BedSnapshotVisitor visitor)
    {
        foreach (var snap in _snapshots)
        {
            var b = snap.Basin;
            void Visit(ReadOnlySpan<byte> bytes) => visitor(b.Descriptor.Id,Meter.Create(b.OriginX),
                Meter.Create(b.OriginZ),b.Width,b.Height,b.CellCount,b.PublishPack,new BedReadView(bytes));
            if (snap.Image!=null) snap.Image.VisitBed(Visit);
            else Visit(snap.BedDelta);
        }
    }
}
