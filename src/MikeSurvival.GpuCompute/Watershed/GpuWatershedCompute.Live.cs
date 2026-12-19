using System;
using System.Diagnostics;
using System.Runtime.InteropServices;
using System.Threading;
using MikeSurvival.Model;

namespace MikeSurvival.GpuCompute;

public sealed partial class GpuWatershedCompute
{
    private const int LiveSide = 80; // [D] covers retained blocks, projection halo and interpolation stencil
    private const int LiveStride = LiveWindowLayout.RecordBytes;
    private const int LiveBytes = LiveSide * LiveSide * LiveStride + sizeof(uint);

    private VulkanComputeDevice.GpuBuffer? _bufLive;
    private VulkanComputeDevice.GpuComputePipeline? _pipelineLive;
    private volatile DisplayView? _liveView;
    private int _liveUpdates;

    public ILiveWaterView? LiveWater => _liveView;
    public int LiveWaterUpdates => Volatile.Read(ref _liveUpdates);
    public (int Step, int ActiveParents, long BasinParents) LiveWork => _liveView?.Work ?? default;

    private sealed record LiveWindow(int X, int Z, byte[] Bytes)
    {
        public int? Offset(int gridIndex, int width)
        {
            int x = gridIndex % width - X;
            int z = gridIndex / width - Z;
            return (uint)x < LiveSide && (uint)z < LiveSide ? (z * LiveSide + x) * LiveStride : null;
        }
    }

    private static bool AreSnapshotsCurrent(BasinSnapshot[] snapshots)
    {
        foreach (var snap in snapshots)
        {
            if (Volatile.Read(ref snap.Basin.DisplayTerrainRevision) != snap.DisplayTerrainRevision)
                return false;
        }
        return true;
    }

    private sealed class DisplayView(
        BasinSnapshot[] snapshots,
        int revision,
        (int Step, int ActiveParents, long BasinParents) work) : ILiveWaterView
    {
        internal BasinSnapshot[] Snapshots => snapshots;

        public int PublicationRevision => revision;
        public (int Step, int ActiveParents, long BasinParents) Work => work;
        public WaterControlReader? CaptureWaterControls() => ReaderFor(snapshots);

        public bool HasSurfaceWater(Meter xMeters, Meter zMeters)
            => TryReadSurfaceWater(snapshots, xMeters, zMeters);

        public Meter SampleSurfaceIceMeters(Meter xMeters, Meter zMeters)
            => ReadSurfaceIceMeters(snapshots, xMeters, zMeters);

        public bool TrySampleColumn(
            Meter xMeters,
            Meter zMeters,
            out Meter deltaMeters,
            out Meter? stageAslMeters,
            out Fraction saturationFrac,
            out SpeedMps speedMps,
            out Fraction dirXFrac,
            out Fraction dirZFrac)
            => TryReadColumn(
                snapshots,
                xMeters,
                zMeters,
                out deltaMeters,
                out stageAslMeters,
                out saturationFrac,
                out speedMps,
                out dirXFrac,
                out dirZFrac);

        public bool TrySampleBedDeltaMeters(Meter xMeters, Meter zMeters, out Meter deltaMeters)
            => TryReadBedDeltaMeters(snapshots, xMeters, zMeters, out deltaMeters);

        public void MeasureSection(
            Meter xMeters,
            Meter zMeters,
            Fraction flowX,
            Fraction flowZ,
            out Meter widthMeters,
            out DischargeM3PerSec dischargeM3PerSec)
            => MeasureSectionFromSnapshots(snapshots, xMeters, zMeters, flowX, flowZ, out widthMeters, out dischargeM3PerSec);
    }

    // Worker only. Each publication replaces one window. Older views stay
    // immutable while a projection or a section is being sampled.
    private sealed class LivePublisher(GpuWatershedCompute owner, double xMeters, double zMeters, bool clip)
    {
        private int _viewsRevision = Volatile.Read(ref owner._publicationRevision);
        private BasinSnapshot[] _views = owner._snapshots;
        private long _lastCaptureTimestampTicks;
        private ResidentSubBasin? _previous;

        public void Capture(ResidentSubBasin b, int step)
        {
            if (ReferenceEquals(b, _previous) && Stopwatch.GetElapsedTime(_lastCaptureTimestampTicks).TotalMilliseconds < 200.0)
                return;
            _lastCaptureTimestampTicks = Stopwatch.GetTimestamp();
            _previous = b;

            lock (owner._queueLock)
            {
                if (owner._hasPendingLiveRequest)
                {
                    xMeters = owner._pendingLiveRequest.WorldX;
                    zMeters = owner._pendingLiveRequest.WorldZ;
                }
            }

            int pubRev = Volatile.Read(ref owner._publicationRevision);
            if (pubRev != _viewsRevision)
            {
                _views = owner._snapshots;
                _viewsRevision = pubRev;
            }
            if (!AreSnapshotsCurrent(_views))
            {
                owner._liveView = null;
                return;
            }

            double dx = UnifiedWatershedConstants.CellSizeMeters.Meters().ToDisplayDouble();
            int x0 = (int)Math.Floor((xMeters - b.OriginX) / dx) - LiveSide / 2;
            int z0 = (int)Math.Floor((zMeters - b.OriginZ) / dx) - LiveSide / 2;
            if (!OwnsCells(b, x0, z0))
                return;

            int index = Array.FindIndex(_views, s => s.Basin.Descriptor.Id == b.Descriptor.Id);
            if (index < 0)
                return;

            var vk = owner._vk!;
            vk.ComputeListBegin();
            vk.BindPipeline(owner._pipelineLive!);
            vk.BindDescriptorSet(b.LiveDescriptor(b.ActiveBank, b.CurrBuf));
            ReadOnlySpan<int> window = stackalloc int[] { b.Width, b.Height, x0, z0, 1 };
            vk.PushConstants(MemoryMarshal.AsBytes(window));
            vk.Dispatch(LiveSide / 8, LiveSide / 8, 1u);
            byte[] bytes = new byte[LiveBytes];
            vk.SubmitAndReadBuffer(owner._bufLive!, 0UL, bytes);

            _views = (BasinSnapshot[])_views.Clone();
            _views[index] = _views[index] with { Window = new LiveWindow(x0, z0, bytes) };
            int active = BitConverter.ToInt32(bytes, LiveBytes - sizeof(uint));
            owner._liveView = new DisplayView(
                _views,
                Interlocked.Increment(ref owner._liveUpdates),
                (step, active, b.Descriptor.InBasinCellCount));
            if (clip)
                owner._latestClipmapSnapshot = owner.PackCompositedClipmapOnWorker(xMeters, zMeters, 1f, 0.0, b);
        }

        private static bool OwnsCells(ResidentSubBasin b, int x0, int z0)
        {
            for (int iz = Math.Max(0, z0); iz < Math.Min(b.Height, z0 + LiveSide); iz++)
            {
                for (int ix = Math.Max(0, x0); ix < Math.Min(b.Width, x0 + LiveSide); ix++)
                {
                    int i = b.ToPublishedStorageIndex(iz * b.Width + ix);
                    if (i >= 0 && (b.CpuStatics[i].PackedBioFlags & InBasinFlagBit) != 0u)
                        return true;
                }
            }
            return false;
        }
    }
}
