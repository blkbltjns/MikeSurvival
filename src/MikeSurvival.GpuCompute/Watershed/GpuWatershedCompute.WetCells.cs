using System;
using System.Runtime.InteropServices;
using System.Threading;
using MikeSurvival.Model;

namespace MikeSurvival.GpuCompute;

public sealed partial class GpuWatershedCompute
{
    // Page snapshots own their compact adaptive cell arrays. A cache reader streams the
    // same bytes into the device while the validated file is open, without a second copy.
    private sealed class WetSnapshot(int activeCells)
    {
        public const int BlockCells = 1 << 15; // 32,768 cells * 64 B = 2 MiB per block
        public int ActiveCells { get; } = activeCells;
        public uint[] Dir { get; init; } = [];
        public byte[][] Blocks { get; init; } = [];
        public Action<GpuWatershedCompute, ResidentSubBasin>? StreamUpload { get; init; }

        public GpuAdaptiveSurfaceCell Cell(int cellId)
        {
            int zeroBased = cellId - 1;
            int block = zeroBased / BlockCells;
            int byteOffset = (zeroBased % BlockCells) * (int)AdaptiveCellBytes;
            return MemoryMarshal.Read<GpuAdaptiveSurfaceCell>(Blocks[block].AsSpan(byteOffset, (int)AdaptiveCellBytes));
        }

        public void Upload(GpuWatershedCompute gpu, ResidentSubBasin b)
        {
            if ((uint)ActiveCells > (uint)b.CellCapacity)
                throw new InvalidOperationException("Adaptive surface cells exceed basin capacity.");
            if (b.Sparse && ActiveCells > Volatile.Read(ref b.CommittedCells))
                gpu.BackCells(b, ActiveCells);
            b.ActiveBank = 0;
            Volatile.Write(ref b.ActiveCellsCount, ActiveCells);
            if (StreamUpload != null)
            {
                StreamUpload(gpu, b);
                return;
            }
            var vk = gpu._vk!;
            for (int i = 0; i < Dir.Length; i += ChunkElements)
            {
                int count = Math.Min(ChunkElements, Dir.Length - i);
                vk.BufferUpdate(b.BufCellDirectory[0]!, 4UL * (ulong)i, MemoryMarshal.AsBytes(Dir.AsSpan(i, count)));
            }
            for (int i = 0; i < Blocks.Length; i++)
            {
                ulong firstCell = 1UL + (ulong)i * BlockCells;
                vk.BufferUpdate(b.BufCells[0]!, AdaptiveCellBytes * firstCell, Blocks[i]);
            }
        }
    }

    private WetSnapshot ReadWetPool(ResidentSubBasin b)
    {
        var vk = _vk!;
        int activeCells = Volatile.Read(ref b.ActiveCellsCount);
        int committedCells = Volatile.Read(ref b.CommittedCells);
        if ((uint)activeCells > (uint)b.CellCapacity || (b.Sparse && activeCells > committedCells))
            throw new InvalidOperationException("Adaptive surface cells exceed allocated storage.");
        var dir = new uint[b.CellCount];
        for (int i = 0; i < dir.Length; i += ChunkElements)
        {
            int count = Math.Min(ChunkElements, dir.Length - i);
            vk.BufferGetData(b.BufCellDirectory[b.ActiveBank]!, 4UL * (ulong)i, MemoryMarshal.AsBytes(dir.AsSpan(i, count)));
        }
        int blockCount = activeCells == 0 ? 0 : (activeCells + WetSnapshot.BlockCells - 1) / WetSnapshot.BlockCells;
        var blocks = new byte[blockCount][];
        for (int i = 0; i < blockCount; i++)
        {
            int first = i * WetSnapshot.BlockCells;
            int count = Math.Min(WetSnapshot.BlockCells, activeCells - first);
            byte[] block = new byte[count * (int)AdaptiveCellBytes];
            vk.BufferGetData(b.BufCells[b.ActiveBank]!, AdaptiveCellBytes * (ulong)(1 + first), block);
            blocks[i] = block;
        }
        return new WetSnapshot(activeCells) { Dir = dir, Blocks = blocks };
    }

    private static float KahanMean16(ReadOnlySpan<float> depths)
    {
        float sum = 0f, carry = 0f;
        for (int j = 0; j < 16; j++)
        {
            float inc = depths[j] - carry;
            float updated = sum + inc;
            carry = (updated - sum) - inc;
            sum = updated;
        }
        return sum * 0.0625f;
    }

    private static float AxisRise(ResidentSubBasin b, int parentIndex, int stride)
    {
        int gridIndex = b.ToGridIndex(parentIndex);
        if (stride == 1 && (gridIndex % b.Width == 0 || gridIndex % b.Width + 1 == b.Width))
            return 0f;
        int left = b.ToStorageIndex(gridIndex - stride);
        int right = b.ToStorageIndex(gridIndex + stride);
        var cells = b.CpuStatics;
        if (left < 0 || right < 0 || (cells[left].PackedBioFlags & cells[right].PackedBioFlags & InBasinFlagBit) == 0u)
            return 0f;
        float diffLeft = cells[parentIndex].ElevAslMeters - cells[left].ElevAslMeters;
        float diffRight = cells[right].ElevAslMeters - cells[parentIndex].ElevAslMeters;
        return 0.125f * (Math.Sign(diffLeft) + Math.Sign(diffRight)) * Math.Min(Math.Abs(diffLeft), Math.Abs(diffRight));
    }

    private static float BedOffset(ResidentSubBasin b, int parentIndex, int subcellIndex)
    {
        int profileOffset = b.Profiles.Length == 1 ? 0 : (int)b.Profiles[parentIndex];
        return profileOffset == 0
            ? AxisRise(b, parentIndex, 1) * ((subcellIndex & 3) - 1.5f)
              + AxisRise(b, parentIndex, b.Width) * ((subcellIndex >> 2) - 1.5f)
            : ChannelHypsometry.BedOffset(b.Profiles, parentIndex, subcellIndex);
    }

    private static void ClearSurfaceSample(ref Sample sample)
    {
        sample.Depth = 0f;
        sample.Speed = 0f;
        sample.X = 0f;
        sample.Z = 0f;
        sample.Qx = 0f;
        sample.Qz = 0f;
        sample.WetWeight = 0.0;
        sample.Stage = 0.0;
        sample.BedAslMeters = 0.0;
    }

    private static void SetSurfaceSample(
        BasinSnapshot snap,
        ResidentSubBasin b,
        int parentIndex,
        int subcellIndex,
        float depthMeters,
        float qxM2ps,
        float qzM2ps,
        ref Sample sample)
    {
        double bedAslMeters = (double)b.CpuStatics[parentIndex].ElevAslMeters
            + FineChange(snap, parentIndex, subcellIndex)
            + BedOffset(b, parentIndex, subcellIndex);
        sample.WetWeight = 1.0;
        sample.BedAslMeters = bedAslMeters;
        sample.Stage = bedAslMeters + depthMeters;
        sample.Depth = depthMeters;
        sample.Qx = qxM2ps;
        sample.Qz = qzM2ps;
        float norm = MathF.Sqrt(qxM2ps * qxM2ps + qzM2ps * qzM2ps);
        if (norm > 0f)
        {
            sample.Speed = norm / depthMeters;
            sample.X = qxM2ps / norm;
            sample.Z = qzM2ps / norm;
        }
    }

    private static uint AdaptiveCellAt(BasinSnapshot snap, int fineX, int fineZ, out uint level)
    {
        var b = snap.Basin;
        if (fineX < 0 || fineZ < 0 || fineX >= b.Width * 4 || fineZ >= b.Height * 4)
        {
            level = 0u;
            return 0u;
        }
        int parentIndex = b.ToStorageIndex((fineZ >> 2) * b.Width + (fineX >> 2));
        if (parentIndex < 0)
        {
            level = 0u;
            return 0u;
        }
        uint entry = snap.Dir(parentIndex);
        if (entry == 0u)
        {
            level = 0u;
            return 0u;
        }
        level = entry >> DirLevelShift;
        uint baseId = entry & DirBaseIdMask;
        if (level >= 2u) return baseId;
        if (level == 1u) return baseId + (uint)((fineZ & 2) | ((fineX & 2) >> 1));
        return baseId + (uint)(((fineZ & 3) << 2) | (fineX & 3));
    }

    private static float GetAdaptiveFlux(BasinSnapshot snap, uint cellId, uint component)
    {
        var cell = snap.Cell((int)cellId);
        uint bits = component switch
        {
            0u => cell.FluxX,
            1u => cell.FluxY,
            2u => cell.FluxZ,
            _ => cell.FluxW,
        };
        return BitConverter.UInt32BitsToSingle(bits);
    }

    // East (isZAxis=false) or South (isZAxis=true) face discharge for an adaptive cell.
    private static float AdaptivePositiveFaceFlux(
        BasinSnapshot snap,
        uint cellId,
        int cellX,
        int cellZ,
        uint cellLevel,
        int cellSpan,
        bool isZAxis)
    {
        uint posComp = isZAxis ? 1u : 0u;
        uint negComp = isZAxis ? 3u : 2u;
        int nx0 = isZAxis ? cellX : cellX + cellSpan;
        int nz0 = isZAxis ? cellZ + cellSpan : cellZ;
        uint neighbor0 = AdaptiveCellAt(snap, nx0, nz0, out uint level0);
        if (neighbor0 != 0u)
        {
            if (level0 >= cellLevel)
                return GetAdaptiveFlux(snap, cellId, posComp);
        }
        else if (cellLevel < 3u)
        {
            return 0f;
        }
        int nx1 = isZAxis ? cellX + (cellSpan >> 1) : cellX + cellSpan;
        int nz1 = isZAxis ? cellZ + cellSpan : cellZ + (cellSpan >> 1);
        uint neighbor1 = AdaptiveCellAt(snap, nx1, nz1, out uint level1);
        if (neighbor0 == 0u && (neighbor1 == 0u || level1 >= cellLevel))
            return 0f;
        float flux0 = neighbor0 != 0u ? GetAdaptiveFlux(snap, neighbor0, negComp) : 0f;
        float flux1 = neighbor1 != 0u && level1 < cellLevel ? GetAdaptiveFlux(snap, neighbor1, negComp) : 0f;
        return 0.5f * (flux0 + flux1);
    }

    // West (isZAxis=false) or North (isZAxis=true) face discharge for an adaptive cell.
    private static float AdaptiveNegativeFaceFlux(
        BasinSnapshot snap,
        uint cellId,
        int cellX,
        int cellZ,
        uint cellLevel,
        int cellSpan,
        bool isZAxis)
    {
        uint posComp = isZAxis ? 1u : 0u;
        uint negComp = isZAxis ? 3u : 2u;
        int nx0 = isZAxis ? cellX : cellX - 1;
        int nz0 = isZAxis ? cellZ - 1 : cellZ;
        uint neighbor0 = AdaptiveCellAt(snap, nx0, nz0, out uint level0);
        if (neighbor0 != 0u)
        {
            if (level0 == cellLevel)
                return GetAdaptiveFlux(snap, neighbor0, posComp);
            if (level0 == cellLevel + 1u)
                return GetAdaptiveFlux(snap, cellId, negComp);
        }
        else if (cellLevel < 3u)
        {
            return 0f;
        }
        int nx1 = isZAxis ? cellX + (cellSpan >> 1) : cellX - 1;
        int nz1 = isZAxis ? cellZ - 1 : cellZ + (cellSpan >> 1);
        uint neighbor1 = AdaptiveCellAt(snap, nx1, nz1, out uint level1);
        if (neighbor0 == 0u && (neighbor1 == 0u || level1 >= cellLevel))
            return 0f;
        float flux0 = neighbor0 != 0u ? GetAdaptiveFlux(snap, neighbor0, posComp) : 0f;
        float flux1 = neighbor1 != 0u && level1 < cellLevel ? GetAdaptiveFlux(snap, neighbor1, posComp) : 0f;
        return 0.5f * (flux0 + flux1);
    }

    private static void ReadLevelDepths(BasinSnapshot snap, int parentIndex, int baseId, Span<float> destination)
    {
        if (snap.Edits != null && snap.Edits.TryGetValue(parentIndex, out var edit) && edit.Depths.Length == destination.Length)
        {
            edit.Depths.AsSpan().CopyTo(destination);
            return;
        }
        for (int j = 0; j < destination.Length; j++)
            destination[j] = snap.Cell(baseId + j).GeomY;
    }

    // Read a single half-metre control volume. Soil and ice remain in the
    // overlying column. Surface queries never smear liquid across dry banks.
    private static bool ReadSurface(BasinSnapshot snap, int parentIndex, int subcellIndex, ref Sample sample)
    {
        var b = snap.Basin;
        int? offset = snap.Window?.Offset(b.ToGridIndex(parentIndex), b.Width);
        if (offset is int start)
        {
            float parentLive = BitConverter.ToSingle(snap.Window!.Bytes, start + LiveWindowLayout.SurfaceDepthByteOffset);
            ReadOnlySpan<float> subcellData = MemoryMarshal.Cast<byte, float>(
                snap.Window!.Bytes.AsSpan(start + LiveWindowLayout.SubcellDepthBaseByteOffset, LiveWindowLayout.SubcellSectionBytes));
            float oldLive = KahanMean16(subcellData);
            if (parentLive > 0f && oldLive <= 0f)
                return false; // inactive directory entry awaiting first hydraulic step (matches BasinSnapshot)

            ClearSurfaceSample(ref sample);
            if (parentLive <= 0f)
                return true;

            float depthLive = parentLive == oldLive
                ? subcellData[subcellIndex]
                : (parentLive < oldLive
                    ? subcellData[subcellIndex] * (parentLive / oldLive)
                    : subcellData[subcellIndex] + (parentLive - oldLive));
            if (depthLive <= 0f)
                return true;
            SetSurfaceSample(
                snap, b, parentIndex, subcellIndex, depthLive,
                subcellData[16 + subcellIndex], subcellData[32 + subcellIndex], ref sample);
            return true;
        }

        uint entry = snap.Dir(parentIndex);
        float parentDepth = snap.Dynamic(parentIndex).SurfaceDepth;
        if (entry == 0u && parentDepth > 0f)
            return false; // input awaiting first hydraulic step
        ClearSurfaceSample(ref sample);
        if (entry == 0u || parentDepth <= 0f)
            return true;

        uint level = entry >> DirLevelShift;
        int baseId = (int)(entry & DirBaseIdMask);
        float depthMeters, qxM2ps, qzM2ps;
        if (level == 0u)
        {
            Span<float> subDepths = stackalloc float[16];
            ReadLevelDepths(snap, parentIndex, baseId, subDepths);
            float oldMean = KahanMean16(subDepths);
            depthMeters = parentDepth == oldMean
                ? subDepths[subcellIndex]
                : (parentDepth < oldMean
                    ? subDepths[subcellIndex] * (parentDepth / oldMean)
                    : subDepths[subcellIndex] + (parentDepth - oldMean));
            var cell = snap.Cell(baseId + subcellIndex);
            qxM2ps = BitConverter.UInt32BitsToSingle(cell.FluxX);
            qzM2ps = BitConverter.UInt32BitsToSingle(cell.FluxY);
        }
        else if (level == 1u)
        {
            int quadrant = ((subcellIndex >> 2) & 2) | ((subcellIndex & 3) >> 1);
            Span<float> quadDepths = stackalloc float[4];
            ReadLevelDepths(snap, parentIndex, baseId, quadDepths);
            float oldMean = 0.25f * ((quadDepths[0] + quadDepths[1]) + (quadDepths[2] + quadDepths[3]));
            depthMeters = parentDepth == oldMean
                ? quadDepths[quadrant]
                : (parentDepth < oldMean
                    ? quadDepths[quadrant] * (parentDepth / oldMean)
                    : quadDepths[quadrant] + (parentDepth - oldMean));
            int gridIndex = b.ToGridIndex(parentIndex);
            int fineX = (gridIndex % b.Width) * 4 + (quadrant & 1) * 2;
            int fineZ = (gridIndex / b.Width) * 4 + (quadrant & 2);
            uint cellId = (uint)(baseId + quadrant);
            qxM2ps = AdaptivePositiveFaceFlux(snap, cellId, fineX, fineZ, 1u, 2, isZAxis: false);
            qzM2ps = AdaptivePositiveFaceFlux(snap, cellId, fineX, fineZ, 1u, 2, isZAxis: true);
        }
        else if (level == 2u)
        {
            int gridIndex = b.ToGridIndex(parentIndex);
            int fineX = (gridIndex % b.Width) * 4;
            int fineZ = (gridIndex / b.Width) * 4;
            depthMeters = parentDepth;
            qxM2ps = AdaptivePositiveFaceFlux(snap, (uint)baseId, fineX, fineZ, 2u, 4, isZAxis: false);
            qzM2ps = AdaptivePositiveFaceFlux(snap, (uint)baseId, fineX, fineZ, 2u, 4, isZAxis: true);
        }
        else
        {
            var cell = snap.Cell(baseId);
            depthMeters = parentDepth;
            int superX = (int)(cell.MetaX & 0x7fffu);
            int superZ = (int)((cell.MetaX >> 15) & 0x7fffu);
            int superSpan = 1 << (int)level;
            qxM2ps = 0.5f * (AdaptiveNegativeFaceFlux(snap, (uint)baseId, superX, superZ, level, superSpan, isZAxis: false)
                           + AdaptivePositiveFaceFlux(snap, (uint)baseId, superX, superZ, level, superSpan, isZAxis: false));
            qzM2ps = 0.5f * (AdaptiveNegativeFaceFlux(snap, (uint)baseId, superX, superZ, level, superSpan, isZAxis: true)
                           + AdaptivePositiveFaceFlux(snap, (uint)baseId, superX, superZ, level, superSpan, isZAxis: true));
        }

        if (depthMeters <= 0f)
            return true;
        SetSurfaceSample(snap, b, parentIndex, subcellIndex, depthMeters, qxM2ps, qzM2ps, ref sample);
        return true;
    }

    public bool TryReadWetDepths(Meter xMeters, Meter zMeters, Span<Meter> depthsMeters)
    {
        if (depthsMeters.Length != 16)
            throw new ArgumentException("Provide a 4 by 4 depth grid.", nameof(depthsMeters));
        depthsMeters.Clear();

        BasinSnapshot[] snapshots = _snapshots;
        if (!AreSnapshotsCurrent(snapshots))
            return false;

        foreach (var snap in snapshots)
        {
            var b = snap.Basin;
            if (!b.Descriptor.TryWorldToCell(xMeters, zMeters, out int x, out int z))
                continue;
            int parentIndex = b.ToPublishedStorageIndex(z * b.Width + x);
            if (parentIndex < 0 || (b.CpuStatics[parentIndex].PackedBioFlags & InBasinFlagBit) == 0u)
                continue;
            uint entry = snap.Dir(parentIndex);
            if (entry == 0u || snap.Dynamic(parentIndex).SurfaceDepth <= 0f)
                return false;

            uint level = entry >> DirLevelShift;
            int baseId = (int)(entry & DirBaseIdMask);
            if (level == 0u)
            {
                Span<float> subDepths = stackalloc float[16];
                ReadLevelDepths(snap, parentIndex, baseId, subDepths);
                for (int k = 0; k < 16; k++)
                    depthsMeters[k] = Meter.Create(subDepths[k]);
            }
            else if (level == 1u)
            {
                Span<float> quadDepths = stackalloc float[4];
                ReadLevelDepths(snap, parentIndex, baseId, quadDepths);
                for (int k = 0; k < 16; k++)
                {
                    int quadrant = ((k >> 2) & 2) | ((k & 3) >> 1);
                    depthsMeters[k] = Meter.Create(quadDepths[quadrant]);
                }
            }
            else
            {
                Meter uniformDepth = Meter.Create(snap.Dynamic(parentIndex).SurfaceDepth);
                for (int k = 0; k < 16; k++)
                    depthsMeters[k] = uniformDepth;
            }

            Thread.MemoryBarrier();
            if (!AreSnapshotsCurrent(snapshots))
            {
                depthsMeters.Clear();
                return false;
            }
            return true;
        }
        return false;
    }
}
