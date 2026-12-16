using System;
using System.Diagnostics;
using System.Runtime.InteropServices;
using System.Threading;
using MikeSurvival.Model;

namespace MikeSurvival.GpuCompute;

public sealed partial class GpuWatershedCompute
{
    private const int LiveSide = 80; // [D] covers retained blocks, projection halo and interpolation stencil
    private const int LiveStride = (8+2+16+48)*sizeof(float);
    private const int LiveBytes = LiveSide*LiveSide*LiveStride + sizeof(uint);
    private VulkanComputeDevice.GpuBuffer? _bufLive, _bufClipClear;
    private VulkanComputeDevice.GpuComputePipeline? _plLive;
    private volatile DisplayView? _liveView;
    private int _liveUpdates;
    public ILiveWaterView? LiveWater => _liveView;
    public int LiveWaterUpdates => Volatile.Read(ref _liveUpdates);
    public (int Step,int ActiveParents,long BasinParents) LiveWork => _liveView?.Work ?? default;

    private sealed record LiveWindow(int X, int Z, byte[] Bytes)
    {
        public int? Offset(int i,int width)
        {
            int x=i%width-X, z=i/width-Z;
            return (uint)x<LiveSide && (uint)z<LiveSide ? (z*LiveSide+x)*LiveStride : null;
        }
    }

    private sealed class DisplayView(BasinSnapshot[] snapshots, int revision, (int Step,int ActiveParents,long BasinParents) work)
        : ILiveWaterView, IWaterControlSource
    {
        public int PublicationRevision => revision;
        public (int Step,int ActiveParents,long BasinParents) Work => work;
        public WaterControlReader CaptureWaterControls() => ReaderFor(snapshots);

        public bool HasSurfaceWater(Meter xMeters,Meter zMeters) =>
            SampleResident(snapshots,xMeters,zMeters,out var cell) && cell.Depth>0;

        public Meter SampleSurfaceIceMeters(Meter xMeters,Meter zMeters) =>
            SampleResident(snapshots,xMeters,zMeters,out var cell) ? Meter.Create(cell.Ice) : Meter.Zero;

        public bool TrySampleColumn(Meter xMeters,Meter zMeters,out Meter deltaMeters,out Meter? stageAslMeters,
            out Fraction saturationFrac,out SpeedMps speedMps,out Fraction dirXFrac,out Fraction dirZFrac)
            => ReadColumn(snapshots,xMeters,zMeters,out deltaMeters,out stageAslMeters,out saturationFrac,
                out speedMps,out dirXFrac,out dirZFrac);

        public bool TrySampleBedDeltaMeters(Meter xMeters,Meter zMeters,out Meter deltaMeters)
        {
            bool found=SampleResident(snapshots,xMeters,zMeters,out var cell,bedOnly:true);
            deltaMeters=Meter.Create(cell.BedDelta);
            return found;
        }

        public void MeasureSection(Meter xMeters,Meter zMeters,Fraction flowX,Fraction flowZ,
            out Meter widthMeters,out DischargeM3PerSec dischargeM3PerSec)
            => ReadSection(snapshots,xMeters,zMeters,flowX,flowZ,out widthMeters,out dischargeM3PerSec);
    }

    // Worker only. Each publication replaces one window. Older views stay
    // immutable while a projection or a section is being sampled.
    private sealed class LivePublisher(GpuWatershedCompute owner,double x,double z,bool clip)
    {
        private BasinSnapshot[] _views = owner._snapshots;
        private long _last;
        private ResidentSubBasin? _previous;

        public void Capture(ResidentSubBasin b,int step,bool final)
        {
            if (!final && b==_previous && Stopwatch.GetElapsedTime(_last).TotalMilliseconds<200) return;
            _last=Stopwatch.GetTimestamp();
            _previous=b;
            lock (owner._queueLock)
            {
                if (owner._hasPendingLiveRequest)
                {
                    x=owner._pendingLiveRequest.WorldX;
                    z=owner._pendingLiveRequest.WorldZ;
                }
            }
            double dx=UnifiedWatershedConstants.CellSizeMeters.Meters().ToDisplayDouble();
            int x0=(int)Math.Floor((x-b.OriginX)/dx)-LiveSide/2;
            int z0=(int)Math.Floor((z-b.OriginZ)/dx)-LiveSide/2;
            if (!OwnsCells(b,x0,z0)) return;
            int index=Array.FindIndex(_views,s=>s.Basin.Descriptor.Id==b.Descriptor.Id);
            if (index<0) return;

            var vk=owner._vk!;
            vk.ComputeListBegin();
            vk.BindPipeline(owner._plLive!);
            vk.BindDescriptorSet(b.UsLive[b.ActiveBank, b.CurrBuf]!);
            ReadOnlySpan<int> window=stackalloc int[] { b.Width,b.Height,x0,z0,final ? 0 : 1 };
            vk.PushConstants(MemoryMarshal.AsBytes(window));
            vk.Dispatch(LiveSide/8,LiveSide/8,1);
            vk.ComputeListEnd();
            byte[] bytes=vk.BufferGetData(owner._bufLive!);
            _views=(BasinSnapshot[])_views.Clone();
            _views[index]=_views[index] with { Window=new LiveWindow(x0,z0,bytes) };
            int active=BitConverter.ToInt32(bytes,LiveBytes-sizeof(uint));
            owner._liveView=new DisplayView(_views,Interlocked.Increment(ref owner._liveUpdates),
                (step,active,b.Descriptor.InBasinCellCount));
            if (clip)
                owner._latestClipmapSnapshot=owner.PackCompositedClipmapOnWorker(x,z,1f,0,final ? null : b);
        }

        private static bool OwnsCells(ResidentSubBasin b,int x0,int z0)
        {
            for(int iz=Math.Max(0,z0);iz<Math.Min(b.Height,z0+LiveSide);iz++)
            for(int ix=Math.Max(0,x0);ix<Math.Min(b.Width,x0+LiveSide);ix++)
            {
                int i = b.PublishPack(iz*b.Width+ix);
                if (i >= 0 && (b.CpuStatics[i].PackedBioFlags&0x01000000u)!=0) return true;
            }
            return false;
        }
    }
}
