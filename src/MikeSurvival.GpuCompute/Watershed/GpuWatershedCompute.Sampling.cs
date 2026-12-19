using System;
using System.Collections.Generic;
using System.Numerics;
using System.Runtime.InteropServices;
using System.Threading;
using MikeSurvival.Model;

namespace MikeSurvival.GpuCompute;

public sealed partial class GpuWatershedCompute
{
    public bool UploadTerrainDelta2m(Meter worldXMeters, Meter worldZMeters, Meter deltaElevMeters)
        => UploadSolidChange(worldXMeters, worldZMeters, deltaElevMeters, earth: true);

    public bool ApplyObstacleHeight2m(Meter xMeters, Meter zMeters, Meter signedHeightMeters)
        => UploadSolidChange(xMeters, zMeters, signedHeightMeters, earth: false);

    private bool UploadSolidChange(Meter worldXMeters, Meter worldZMeters, Meter deltaElevMeters, bool earth)
        => ApplySingleInput(earth
            ? WaterColumnInput.EarthDelta(worldXMeters, worldZMeters, deltaElevMeters)
            : WaterColumnInput.ObstacleDelta(worldXMeters, worldZMeters, deltaElevMeters));

    /// <summary>
    /// Packs a composited 256x256 (512x512 m @ 2.0 m/texel) RGBA16F clipmap across all overlapping
    /// resident watersheds on <c>Watershed2m-GPU</c> and returns the packed snapshot.
    /// Used on startup and in CLI verification; during live play use <see cref="ExecuteAsyncLiveTickAndPack"/>
    /// via <see cref="PostCoalescedLiveRequest"/> + <see cref="TryConsumeLatestLiveClipmap"/>.
    /// </summary>
    public LiveClipmapSnapshot PackClipmap256Snapshot(
        double centerWorldXMeters,
        double centerWorldZMeters,
        float interpAlpha)
    {
        LiveClipmapSnapshot snap = RunOnGpuThread(() =>
            PackCompositedClipmapOnWorker(centerWorldXMeters, centerWorldZMeters, interpAlpha, lastTickMs: 0.0));

        _latestClipmapSnapshot = snap;
        _lastConsumedClipmapRevision = snap.Revision;
        return snap;
    }

    // Production cell edges are odd world meters. Snapping to zero instead
    // shifts the readback by half a cell and rounds differently across basins.
    private static double WindowOrigin(double center, double basinEdge, double cellSize, int radius)
        => basinEdge + (Math.Floor((center - basinEdge) / cellSize) - radius) * cellSize;

    private LiveClipmapSnapshot PackCompositedClipmapOnWorker(
        double centerWorldXMeters,
        double centerWorldZMeters,
        float interpAlpha,
        double lastTickMs,
        ResidentSubBasin? routing = null)
    {
        ResidentSubBasin primary = EnsurePrimaryBasinOnWorker();
        double dx = UnifiedWatershedConstants.CellSizeMeters.Meters().ToDisplayDouble();
        double clipOriginWorldX = WindowOrigin(centerWorldXMeters, primary.OriginX, dx, ClipmapSizePx / 2);
        double clipOriginWorldZ = WindowOrigin(centerWorldZMeters, primary.OriginZ, dx, ClipmapSizePx / 2);
        double clipSpanM = ClipmapSizePx * dx;
        double clipMaxX = clipOriginWorldX + clipSpanM;
        double clipMaxZ = clipOriginWorldZ + clipSpanM;

        VulkanComputeDevice vk = _vk!;
        vk.BufferCopy(_bufClipClear!, _bufClipmapHalf!, 0UL, 0UL, (ulong)s_clipmapSentinelClearBytes.Length);

        float alpha = Math.Clamp(interpAlpha, 0.0f, 1.0f);
        float invSnowDensity = (float)(1000.0 / UnifiedWatershedConstants.SnowDensityKgPerM3.KgPerM3().ToDisplayDouble());
        float thetaE = (float)UnifiedWatershedConstants.ThetaEFrac.ToDisplayDouble();

        var overlapping = new List<ResidentSubBasin>(_residentBasins.Count);
        foreach (ResidentSubBasin b in _residentBasins.Values)
        {
            if (_activeOnly && !ReferenceEquals(b, primary))
                continue;
            if (!b.OverlapsWorldBox(clipOriginWorldX, clipMaxX, clipOriginWorldZ, clipMaxZ))
                continue;

            int relOriginCx = (int)Math.Round((clipOriginWorldX - b.OriginX) / dx);
            int relOriginCz = (int)Math.Round((clipOriginWorldZ - b.OriginZ) / dx);
            var cp = new GpuClipParams
            {
                GridWidth = (uint)b.Width,
                GridHeight = (uint)b.Height,
                OriginCellX = relOriginCx,
                OriginCellZ = relOriginCz,
                ClipSize = ClipmapSizePx,
                InterpAlpha = alpha,
                InvSnowDensity = invSnowDensity,
                ThetaE = thetaE,
                West = b.West,
                North = b.North,
                East = b.East,
                South = b.South,
                UseLiveRoutingCells = ReferenceEquals(b, routing) ? 1u : 0u,
            };
            vk.BufferUpdate(b.BufClipParams!, 0UL, MemoryMarshal.AsBytes(MemoryMarshal.CreateReadOnlySpan(ref cp, 1)));
            overlapping.Add(b);
        }

        if (overlapping.Count > 0)
        {
            uint groups = (uint)(ClipmapSizePx / 16);
            vk.ComputeListBegin();
            vk.BindPipeline(_pipelinePackClipmap!);
            for (int i = 0; i < overlapping.Count; i++)
            {
                if (i > 0)
                    vk.ComputeListAddBarrier();
                ResidentSubBasin b = overlapping[i];
                vk.BindDescriptorSet(b.PackClipmapDescriptor(b.ActiveBank, b.PrevBuf));
                vk.Dispatch(groups, groups, 1u);
            }
            vk.ComputeListEnd();
        }

        int paged = 0;
        if (!_activeOnly)
        {
            foreach (var page in _pages.Values)
            {
                var b = page.State.Basin;
                if (!b.OverlapsWorldBox(clipOriginWorldX, clipMaxX, clipOriginWorldZ, clipMaxZ))
                    continue;
                int originX = (int)Math.Round((clipOriginWorldX - b.OriginX) / dx);
                int originZ = (int)Math.Round((clipOriginWorldZ - b.OriginZ) / dx);
                if (PackPagedClipmap(page.State, originX, originZ, invSnowDensity, thetaE))
                {
                    b.LastUsedSeq = ++_pageSeq;
                    paged++;
                }
            }
        }

        byte[] rgba16fBytes = new byte[s_clipmapSentinelClearBytes.Length];
        vk.SubmitAndReadBuffer(_bufClipmapHalf!, 0UL, rgba16fBytes);
        long rev = Interlocked.Increment(ref _clipmapRevisionCounter);
        return new LiveClipmapSnapshot
        {
            Revision = rev,
            Rgba16fBytes = rgba16fBytes,
            OriginWorldXZ = new Vector2((float)clipOriginWorldX, (float)clipOriginWorldZ),
            SpanMeters = (float)clipSpanM,
            CompositedBasinCount = overlapping.Count + paged,
            ResidentBasinCount = _residentBasins.Count,
            LastTickMs = lastTickMs,
        };
    }

    // GPU worker publishes only completed states. Camera motion cannot change
    // which samples are authoritative. Keep raw bytes to avoid redundant conversions.
    public void PublishResidentHydrology() => RunOnGpuThread(PublishResidentHydrologyOnWorker);

    private void PublishResidentHydrologyOnWorker()
    {
        var snapshots = new BasinSnapshot[_activeOnly ? (_primaryBasin == null ? 0 : 1) : _residentBasins.Count + _pages.Count];
        int k = 0;
        foreach (var b in _residentBasins.Values)
        {
            if (_activeOnly && !ReferenceEquals(b, _primaryBasin))
                continue;
            if (b.AwaitingInput)
                throw new WaterInputUnavailableException();
            b.Published ??= ReadBasinSnapshot(b);
            snapshots[k++] = b.Published;
        }
        if (!_activeOnly)
        {
            foreach (var page in _pages.Values)
            {
                if (page.State.Basin.AwaitingInput)
                    throw new WaterInputUnavailableException();
                snapshots[k++] = page.State;
            }
        }

        // Edits and publication share this worker. Retained display windows keep
        // their own revision even when the dynamic buffers have not changed.
        for (int i = 0; i < snapshots.Length; ++i)
        {
            var snap = snapshots[i];
            long revision = snap.Basin.DisplayTerrainRevision;
            if (revision != snap.DisplayTerrainRevision)
            {
                var updated = snap with { DisplayTerrainRevision = revision };
                snapshots[i] = updated;
                var id = snap.Basin.Descriptor.Id;
                if (ReferenceEquals(snap.Basin.Published, snap))
                    snap.Basin.Published = updated;
                if (_pages.TryGetValue(id, out var page) && ReferenceEquals(page.State, snap))
                    _pages[id] = (updated, page.Tiles, page.Loss);
            }
        }
        Array.Sort(snapshots, (a, b) => a.Basin.Descriptor.Id.Value.CompareTo(b.Basin.Descriptor.Id.Value));
        _publishedMinute = _primaryBasin?.LastCanonicalMinute ?? -1;
        _unpublishedTerrainInput = false;
        _snapshots = snapshots;
        _liveView = null;
        Interlocked.Increment(ref _publicationRevision);
    }

    private static bool SampleResident(
        BasinSnapshot[] snapshots,
        Meter xMeters,
        Meter zMeters,
        out Sample sample,
        bool bedOnly = false,
        bool fine = false)
    {
        sample = default;
        if (snapshots.Length == 0)
            return false;

        double x = xMeters.Meters().ToDisplayDouble(), z = zMeters.Meters().ToDisplayDouble();
        double dx = UnifiedWatershedConstants.CellSizeMeters.Meters().ToDisplayDouble();
        float theta = (float)UnifiedWatershedConstants.ThetaEFrac.ToDisplayDouble();
        float total = 0f;
        BasinSnapshot? owner = null;
        int ownerIndex = 0, subcell = 0;

        foreach (var snap in snapshots)
        {
            var b = snap.Basin;
            double gx = (x - b.OriginX) / dx, gz = (z - b.OriginZ) / dx;
            if (gx < -0.5 || gz < -0.5 || gx >= b.Width + 0.5 || gz >= b.Height + 0.5)
                continue;
            int cx = (int)Math.Floor(gx), cz = (int)Math.Floor(gz);
            if ((uint)cx < (uint)b.Width && (uint)cz < (uint)b.Height
                && b.ToPublishedStorageIndex(cz * b.Width + cx) is int packed && packed >= 0
                && (b.CpuStatics[packed].PackedBioFlags & InBasinFlagBit) != 0u)
            {
                owner = snap;
                ownerIndex = packed;
                subcell = 4 * Math.Min(3, (int)((gz - cz) * 4.0)) + Math.Min(3, (int)((gx - cx) * 4.0));
                if (bedOnly)
                {
                    sample.BedDelta = InterpolateBed(snapshots, x, z, dx);
                    return true;
                }
            }
            if (bedOnly)
                continue;

            int x0 = (int)Math.Floor(gx - 0.5), z0 = (int)Math.Floor(gz - 0.5);
            float tx = (float)(gx - 0.5 - x0), tz = (float)(gz - 0.5 - z0);
            for (int corner = 0; corner < 4; ++corner)
            {
                int ix = x0 + (corner & 1), iz = z0 + (corner >> 1);
                if ((uint)ix >= (uint)b.Width || (uint)iz >= (uint)b.Height)
                    continue;
                int i = b.ToPublishedStorageIndex(iz * b.Width + ix);
                if (i < 0)
                    continue;
                var stat = b.CpuStatics[i];
                if ((stat.PackedBioFlags & InBasinFlagBit) == 0u)
                    continue;
                float weight = ((corner & 1) == 0 ? 1f - tx : tx) * (corner < 2 ? 1f - tz : tz);
                if (weight <= 0f)
                    continue;
                total += weight;
                int? offset = snap.Window?.Offset(b.ToGridIndex(i), b.Width);
                float dz = offset is int pos
                    ? BitConverter.ToSingle(snap.Window!.Bytes, pos + LiveWindowLayout.BedMeanByteOffset)
                    : snap.BedMeanMeters(i);
                sample.BedDelta += weight * dz;
                var d = offset is int start
                    ? MemoryMarshal.Read<GpuDynCell>(snap.Window!.Bytes.AsSpan(start + LiveWindowLayout.DynByteOffset))
                    : snap.Dynamic(i);
                sample.Snow += weight * d.SnowWaterEquivMeters;
                sample.Ice += weight * (offset is int p
                    ? BitConverter.ToSingle(snap.Window!.Bytes, p + LiveWindowLayout.IceThicknessByteOffset)
                    : snap.IceThicknessMeters(i));
                float capacity = (stat.RegolithDepthMeters + dz) * theta;
                if (capacity > 0f)
                    sample.Saturation += weight * Math.Clamp(d.SoilWater / capacity, 0f, 1f);
                sample.Depth += weight * d.SurfaceDepth;
                if (d.SurfaceDepth > 0f)
                {
                    sample.WetWeight += weight;
                    double bedElev = (double)stat.ElevAslMeters + dz;
                    sample.BedAslMeters += weight * bedElev;
                    sample.Stage += weight * (bedElev + ChannelHypsometry.StageOffset(b.Profiles, i, d.SurfaceDepth));
                    sample.Qx += weight * d.QxE;
                    sample.Qz += weight * d.QzS;
                }
            }
        }

        if (owner is null || total <= 0f)
        {
            sample = default;
            return false;
        }
        sample.Snow /= total;
        sample.Ice /= total;
        sample.Saturation /= total;
        sample.Depth /= total;
        sample.BedDelta /= total;
        if (fine)
            sample.BedDelta = InterpolateBed(snapshots, x, z, dx);
        sample.Qx /= total;
        sample.Qz /= total;
        if (fine && ReadSurface(owner, ownerIndex, subcell, ref sample))
        {
            sample.UsesWetGrid = true;
            return true;
        }
        float norm = MathF.Sqrt(sample.Qx * sample.Qx + sample.Qz * sample.Qz);
        if (norm > 0f && sample.Depth > 0f)
        {
            sample.Speed = norm / sample.Depth;
            sample.X = sample.Qx / norm;
            sample.Z = sample.Qz / norm;
        }
        return true;
    }

    // Shared revision-guarded query helpers used by both GpuWatershedCompute and DisplayView.
    private static bool TryReadSurfaceWater(BasinSnapshot[] snapshots, Meter xMeters, Meter zMeters)
    {
        if (!AreSnapshotsCurrent(snapshots) || !SampleResident(snapshots, xMeters, zMeters, out var cell) || cell.Depth <= 0f)
            return false;
        Thread.MemoryBarrier();
        return AreSnapshotsCurrent(snapshots);
    }

    private static Meter ReadSurfaceIceMeters(BasinSnapshot[] snapshots, Meter xMeters, Meter zMeters)
    {
        if (!AreSnapshotsCurrent(snapshots) || !SampleResident(snapshots, xMeters, zMeters, out var cell))
            return Meter.Zero;
        Thread.MemoryBarrier();
        return AreSnapshotsCurrent(snapshots) ? Meter.Create(cell.Ice) : Meter.Zero;
    }

    private static bool TryReadSampleAt(
        BasinSnapshot[] snapshots,
        Meter xMeters,
        Meter zMeters,
        out Meter snowSweMeters,
        out Fraction soilSaturationFrac,
        out Meter surfaceDepthMeters,
        out SpeedMps flowSpeedMps,
        out Fraction flowDirXFrac,
        out Fraction flowDirZFrac)
    {
        if (AreSnapshotsCurrent(snapshots) && SampleResident(snapshots, xMeters, zMeters, out var sample))
        {
            Thread.MemoryBarrier();
            if (AreSnapshotsCurrent(snapshots))
            {
                snowSweMeters = Meter.Create(sample.Snow);
                soilSaturationFrac = Fraction.Of(sample.Saturation);
                surfaceDepthMeters = Meter.Create(sample.Depth);
                flowSpeedMps = SpeedMps.Mps(Fraction.Of(sample.Speed));
                flowDirXFrac = Fraction.Of(sample.X);
                flowDirZFrac = Fraction.Of(sample.Z);
                return true;
            }
        }
        snowSweMeters = Meter.Zero;
        soilSaturationFrac = Fraction.Zero;
        surfaceDepthMeters = Meter.Zero;
        flowSpeedMps = SpeedMps.Zero;
        flowDirXFrac = Fraction.Zero;
        flowDirZFrac = Fraction.Zero;
        return false;
    }

    private static bool TryReadSurfaceStageAt(BasinSnapshot[] snapshots, Meter xMeters, Meter zMeters, out Meter waterSurfaceAslMeters)
    {
        waterSurfaceAslMeters = Meter.Zero;
        if (!AreSnapshotsCurrent(snapshots) || !SampleResident(snapshots, xMeters, zMeters, out var sample, fine: true) || sample.WetWeight <= 0.0)
            return false;
        Thread.MemoryBarrier();
        if (!AreSnapshotsCurrent(snapshots))
            return false;
        waterSurfaceAslMeters = Meter.Create(sample.Stage / sample.WetWeight);
        return true;
    }

    private static bool TryReadColumn(
        BasinSnapshot[] snapshots,
        Meter xMeters,
        Meter zMeters,
        out Meter deltaMeters,
        out Meter? stageAslMeters,
        out Fraction saturationFrac,
        out SpeedMps speedMps,
        out Fraction dirXFrac,
        out Fraction dirZFrac)
    {
        if (AreSnapshotsCurrent(snapshots) && SampleResident(snapshots, xMeters, zMeters, out var cell, fine: true))
        {
            Thread.MemoryBarrier();
            if (AreSnapshotsCurrent(snapshots))
            {
                deltaMeters = Meter.Create(cell.BedDelta);
                stageAslMeters = cell.WetWeight > 0.0 ? Meter.Create(cell.Stage / cell.WetWeight) : null;
                saturationFrac = Fraction.Of(cell.Saturation);
                speedMps = SpeedMps.Mps(Fraction.Of(cell.Speed));
                dirXFrac = Fraction.Of(cell.X);
                dirZFrac = Fraction.Of(cell.Z);
                return true;
            }
        }
        deltaMeters = Meter.Zero;
        stageAslMeters = null;
        saturationFrac = Fraction.Zero;
        speedMps = SpeedMps.Zero;
        dirXFrac = Fraction.Zero;
        dirZFrac = Fraction.Zero;
        return false;
    }

    private static bool TryReadBedDeltaMeters(BasinSnapshot[] snapshots, Meter xMeters, Meter zMeters, out Meter deltaMeters)
    {
        if (AreSnapshotsCurrent(snapshots) && SampleResident(snapshots, xMeters, zMeters, out var cell, bedOnly: true))
        {
            Thread.MemoryBarrier();
            if (AreSnapshotsCurrent(snapshots))
            {
                deltaMeters = Meter.Create(cell.BedDelta);
                return true;
            }
        }
        deltaMeters = Meter.Zero;
        return false;
    }

    public bool HasSurfaceWater(Meter xMeters, Meter zMeters)
        => TryReadSurfaceWater(_snapshots, xMeters, zMeters);

    public Meter SampleSurfaceIceMeters(Meter xMeters, Meter zMeters)
        => ReadSurfaceIceMeters(_snapshots, xMeters, zMeters);

    public bool TrySampleAt(
        Meter xMeters,
        Meter zMeters,
        out Meter snowSweMeters,
        out Fraction soilSaturationFrac,
        out Meter surfaceDepthMeters,
        out SpeedMps flowSpeedMps,
        out Fraction flowDirXFrac,
        out Fraction flowDirZFrac)
        => TryReadSampleAt(
            _snapshots,
            xMeters,
            zMeters,
            out snowSweMeters,
            out soilSaturationFrac,
            out surfaceDepthMeters,
            out flowSpeedMps,
            out flowDirXFrac,
            out flowDirZFrac);

    public bool TrySampleSurfaceStageAt(Meter xMeters, Meter zMeters, out Meter waterSurfaceAslMeters)
        => TryReadSurfaceStageAt(_snapshots, xMeters, zMeters, out waterSurfaceAslMeters);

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
            _snapshots,
            xMeters,
            zMeters,
            out deltaMeters,
            out stageAslMeters,
            out saturationFrac,
            out speedMps,
            out dirXFrac,
            out dirZFrac);

    public bool TrySampleBedDeltaMeters(Meter xMeters, Meter zMeters, out Meter deltaMeters)
        => TryReadBedDeltaMeters(_snapshots, xMeters, zMeters, out deltaMeters);

    /// <summary>Inspects owned in-basin cells in the current publication to choose terrain render mesh spacing.</summary>
    public bool HasPublishedSurfaceWater(Meter westMeters, Meter northMeters, Meter spanMeters)
    {
        if (spanMeters <= Meter.Zero)
            return false;
        BasinSnapshot[] snapshots = _snapshots;
        if (!AreSnapshotsCurrent(snapshots))
            return false;

        double west = westMeters.Meters().ToDisplayDouble();
        double north = northMeters.Meters().ToDisplayDouble();
        double span = spanMeters.Meters().ToDisplayDouble();
        double step = UnifiedWatershedConstants.CellSizeMeters.Meters().ToDisplayDouble();
        float wet = (float)UnifiedWatershedConstants.SurfaceWetThresholdMeters.Meters().ToDisplayDouble();

        foreach (var snapshot in snapshots)
        {
            var b = snapshot.Basin;
            if (!b.OverlapsWorldBox(west, west + span, north, north + span))
                continue;
            int x0 = Math.Max(b.West, (int)Math.Floor((west - b.OriginX) / step));
            int z0 = Math.Max(b.North, (int)Math.Floor((north - b.OriginZ) / step));
            int x1 = Math.Min(b.East, (int)Math.Ceiling((west + span - b.OriginX) / step));
            int z1 = Math.Min(b.South, (int)Math.Ceiling((north + span - b.OriginZ) / step));
            for (int z = z0; z < z1; z++)
            {
                for (int x = x0; x < x1; x++)
                {
                    int i = b.ToStorageIndex(z * b.Width + x);
                    if (i >= 0
                        && (b.CpuStatics[i].PackedBioFlags & InBasinFlagBit) != 0u
                        && snapshot.Dynamic(i).SurfaceDepth > wet)
                    {
                        Thread.MemoryBarrier();
                        return AreSnapshotsCurrent(snapshots);
                    }
                }
            }
        }
        return false;
    }

    public bool TrySampleClimateSummary(Meter xMeters, Meter zMeters, out UnifiedCell2mClimateSummary summary)
    {
        summary = default;
        var pub = _publishedPrimary;
        if (pub is not { ClimateSummary: { } clim, Descriptor: { } desc, Basin: { } basin })
            return false;
        if (!desc.TryWorldToCell(xMeters, zMeters, out int cx, out int cz))
            return false;
        int idx = basin.ToPublishedStorageIndex(cz * desc.GridWidth + cx);
        if ((uint)idx >= (uint)clim.Length)
            return false;
        summary = clim[idx];
        return true;
    }

    public UnifiedCell2mDynamic[] ReadBackFullDynamicState()
    {
        return RunOnGpuThread(() =>
        {
            ResidentSubBasin b = EnsurePrimaryBasinOnWorker();
            GpuDynCell[] raw = ReadDynamic(b);
            var result = new UnifiedCell2mDynamic[b.CellCount];
            var ice = FromBytes<float>(_vk!.BufferGetData(b.BufBedDelta!, (ulong)b.CellCount * 4UL, (ulong)b.CellCount * 4UL));
            for (int i = 0; i < b.CellCount; i++)
            {
                // The model constructor normalizes negative depths. A diagnostic
                // read must detect a negative store before that conversion.
                if (!float.IsFinite(raw[i].CanopyStore) || raw[i].CanopyStore < 0f)
                    throw new InvalidOperationException($"Invalid canopy storage at parent {i}: {raw[i].CanopyStore} m.");
                result[i] = ToModelDynamic(raw[i], ice[i]);
            }
            return result;
        });
    }

    private static UnifiedCell2mDynamic ToModelDynamic(GpuDynCell c, float iceMeters)
        => new(
            Meter.Create(c.SnowWaterEquivMeters),
            Meter.Create(c.SoilWater),
            Meter.Create(c.SurfaceDepth),
            Meter.Create(c.CumInfil),
            UnitDischargeM2PerSec.M2PerSec(Fraction.Of(c.QxE)),
            UnitDischargeM2PerSec.M2PerSec(Fraction.Of(c.QzS)),
            Meter.Create(c.CanopyStore),
            Meter.Create(c.LossAccum),
            Meter.Create(iceMeters));
}
