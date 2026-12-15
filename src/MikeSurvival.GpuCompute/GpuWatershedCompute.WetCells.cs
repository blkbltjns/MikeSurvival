using System;
using System.Runtime.InteropServices;
using MikeSurvival.Model;

namespace MikeSurvival.GpuCompute;

public sealed partial class GpuWatershedCompute
{
    // Page snapshots own their compact AMR arrays. A cache reader streams the
    // same bytes into the device while the validated file is open, without a second copy.
    private sealed class WetSnapshot(int cellCount, int activeCells)
    {
        public const int BlockCells = 1 << 15; // 32,768 cells * 64 B = 2 MiB per block
        public int CellCount { get; } = cellCount;
        public int ActiveCells { get; } = activeCells;
        public uint[] Dir { get; init; } = [];
        public byte[][] Blocks { get; init; } = [];
        public Action<GpuWatershedCompute, ResidentSubBasin>? StreamUpload { get; init; }

        public GpuAmrCell Cell(int cellId)
        {
            int zeroBased = cellId - 1;
            int block = zeroBased / BlockCells;
            int byteOffset = (zeroBased % BlockCells) * (int)AmrCellBytes;
            return MemoryMarshal.Read<GpuAmrCell>(Blocks[block].AsSpan(byteOffset, (int)AmrCellBytes));
        }

        public void Upload(GpuWatershedCompute gpu, ResidentSubBasin b)
        {
            if ((uint)ActiveCells > (uint)b.CellCapacity)
                throw new InvalidOperationException("Adaptive surface cells exceed basin capacity.");
            if (b.Sparse && ActiveCells > b.CommittedCells)
                gpu.BackCells(b, ActiveCells);
            b.ActiveBank = 0;
            b.ActiveCellsCount = ActiveCells;
            if (StreamUpload != null) { StreamUpload(gpu, b); return; }
            var vk = gpu._vk!;
            for (int i = 0; i < Dir.Length; i += ChunkElements)
            {
                int count = Math.Min(ChunkElements, Dir.Length - i);
                vk.BufferUpdate(b.BufDir[0]!, 4UL * (ulong)i, MemoryMarshal.AsBytes(Dir.AsSpan(i, count)));
            }
            for (int i = 0; i < Blocks.Length; i++)
            {
                ulong firstCell = 1UL + (ulong)i * (ulong)BlockCells;
                vk.BufferUpdate(b.BufCells[0]!, AmrCellBytes * firstCell, Blocks[i]);
            }
        }
    }

    private WetSnapshot ReadWetPool(ResidentSubBasin b)
    {
        var vk = _vk!;
        int active = b.ActiveCellsCount;
        if ((uint)active > (uint)b.CellCapacity || (b.Sparse && active > b.CommittedCells))
            throw new InvalidOperationException("Adaptive surface cells exceed allocated storage.");
        var dir = new uint[b.CellCount];
        for (int i = 0; i < dir.Length; i += ChunkElements)
        {
            int count = Math.Min(ChunkElements, dir.Length - i);
            vk.BufferGetData(b.BufDir[b.ActiveBank]!, 4UL * (ulong)i, MemoryMarshal.AsBytes(dir.AsSpan(i, count)));
        }
        int blockCount = active == 0 ? 0 : (active + WetSnapshot.BlockCells - 1) / WetSnapshot.BlockCells;
        var blocks = new byte[blockCount][];
        for (int i = 0; i < blockCount; i++)
        {
            int first = i * WetSnapshot.BlockCells;
            int count = Math.Min(WetSnapshot.BlockCells, active - first);
            byte[] block = new byte[count * (int)AmrCellBytes];
            vk.BufferGetData(b.BufCells[b.ActiveBank]!, AmrCellBytes * (ulong)(1 + first), block);
            blocks[i] = block;
        }
        return new WetSnapshot(b.CellCount, active) { Dir = dir, Blocks = blocks };
    }

    private static float KahanMean16(ReadOnlySpan<float> h)
    {
        float vol = 0f, carry = 0f;
        for (int j = 0; j < 16; j++)
        {
            float inc = h[j] - carry;
            float upd = vol + inc;
            carry = (upd - vol) - inc;
            vol = upd;
        }
        return vol * 0.0625f;
    }

    private static float AxisRise(ResidentSubBasin b, int i, int stride)
    {
        int logical = b.Logical(i);
        if (stride == 1 && (logical % b.Width == 0 || logical % b.Width + 1 == b.Width)) return 0;
        int left = b.Pack(logical - stride), right = b.Pack(logical + stride);
        var cells = b.CpuStatics;
        if (left < 0 || right < 0 || (cells[left].PackedBioFlags & cells[right].PackedBioFlags & 0x01000000u) == 0) return 0;
        float a = cells[i].Elev - cells[left].Elev, c = cells[right].Elev - cells[i].Elev;
        return 0.125f * (Math.Sign(a) + Math.Sign(c)) * Math.Min(Math.Abs(a), Math.Abs(c));
    }

    private static float BedOffset(ResidentSubBasin b, int i, int k)
    {
        int p = b.Profiles.Length == 1 ? 0 : (int)b.Profiles[i];
        int n = p == 0 ? 0 : (int)b.Profiles[p];
        return p == 0
            ? AxisRise(b, i, 1) * ((k & 3) - 1.5f) + AxisRise(b, i, b.Width) * ((k >> 2) - 1.5f)
            : BitConverter.UInt32BitsToSingle(b.Profiles[p + 1 + 4 * n + 2 * n * n + k]);
    }

    private static void SetSurfaceSample(BasinSnapshot snap, ResidentSubBasin b, int i, int k,
        float depth, float qx, float qz, ref Sample sample)
    {
        float bedOffset = BedOffset(b, i, k);
        sample.WetWeight = 1;
        sample.Stage = (double)b.CpuStatics[i].Elev + FineChange(snap, i, k) + bedOffset + depth;
        sample.Depth = depth;
        sample.Qx = qx;
        sample.Qz = qz;
        float norm = MathF.Sqrt(qx * qx + qz * qz);
        if (norm > 0)
        {
            sample.Speed = norm / depth;
            sample.X = qx / norm;
            sample.Z = qz / norm;
        }
    }

    // Read a single half-metre control volume. Soil and ice remain in the
    // overlying column. Surface queries never smear liquid across dry banks.
    private static bool ReadSurface(BasinSnapshot snap, int i, int k, ref Sample sample)
    {
        var b = snap.Basin;
        int? offset = snap.Window?.Offset(b.Logical(i), b.Width);
        if (offset is int start)
        {
            float parentLive = BitConverter.ToSingle(snap.Window!.Bytes, start + 8);
            sample.Depth = sample.Speed = sample.X = sample.Z = sample.Qx = sample.Qz = 0;
            sample.WetWeight = sample.Stage = 0;
            if (parentLive <= 0) return true;

            ReadOnlySpan<float> wet = MemoryMarshal.Cast<byte, float>(snap.Window!.Bytes.AsSpan(start + 26 * 4, 48 * 4));
            float oldLive = KahanMean16(wet);
            float depthLive = parentLive == oldLive ? wet[k]
                : (parentLive < oldLive ? wet[k] * (parentLive / oldLive) : wet[k] + (parentLive - oldLive));
            if (depthLive <= 0) return true;
            SetSurfaceSample(snap, b, i, k, depthLive, wet[16 + k], wet[32 + k], ref sample);
            return true;
        }

        uint entry = snap.Dir(i);
        float parent = snap.Dynamic(i).SurfaceDepth;
        if (entry == 0u && parent > 0) return false; // input awaiting first hydraulic step
        sample.Depth = sample.Speed = sample.X = sample.Z = sample.Qx = sample.Qz = 0;
        sample.WetWeight = sample.Stage = 0;
        if (entry == 0u || parent <= 0) return true;

        uint lvl = entry >> 29;
        int baseId = (int)(entry & 0x03ffffffu);
        float depth, qx, qz;
        if (lvl == 0u)
        {
            Span<float> h = stackalloc float[16];
            if (snap.Edits != null && snap.Edits.TryGetValue(i, out var edit) && edit.Depths.Length == 16)
                edit.Depths.AsSpan().CopyTo(h);
            else
                for (int j = 0; j < 16; j++) h[j] = snap.Cell(baseId + j).GeomY;
            float old = KahanMean16(h);
            depth = parent == old ? h[k]
                : (parent < old ? h[k] * (parent / old) : h[k] + (parent - old));
            var cell = snap.Cell(baseId + k);
            qx = BitConverter.UInt32BitsToSingle(cell.FluxX);
            qz = BitConverter.UInt32BitsToSingle(cell.FluxY);
        }
        else if (lvl == 1u)
        {
            int q = ((k >> 2) & 2) | ((k & 3) >> 1);
            Span<float> h = stackalloc float[4];
            if (snap.Edits != null && snap.Edits.TryGetValue(i, out var edit) && edit.Depths.Length == 4)
                edit.Depths.AsSpan().CopyTo(h);
            else
                for (int j = 0; j < 4; j++) h[j] = snap.Cell(baseId + j).GeomY;
            float old = 0.25f * ((h[0] + h[1]) + (h[2] + h[3]));
            depth = parent == old ? h[q]
                : (parent < old ? h[q] * (parent / old) : h[q] + (parent - old));
            var cell = snap.Cell(baseId + q);
            qx = BitConverter.UInt32BitsToSingle(cell.FluxX);
            qz = BitConverter.UInt32BitsToSingle(cell.FluxY);
        }
        else
        {
            var cell = snap.Cell(baseId);
            depth = parent;
            qx = BitConverter.UInt32BitsToSingle(cell.FluxX);
            qz = BitConverter.UInt32BitsToSingle(cell.FluxY);
        }
        if (depth <= 0) return true;
        SetSurfaceSample(snap, b, i, k, depth, qx, qz, ref sample);
        return true;
    }

    public bool TryReadWetDepths(Meter xMeters, Meter zMeters, Span<Meter> depthsMeters)
    {
        if (depthsMeters.Length != 16) throw new ArgumentException("Provide a 4 by 4 depth grid.");
        depthsMeters.Clear();
        foreach (var snap in _snapshots)
        {
            var b = snap.Basin;
            if (!b.Descriptor.TryWorldToCell(xMeters, zMeters, out int x, out int z)) continue;
            int i = b.PublishPack(z * b.Width + x);
            if (i < 0 || (b.CpuStatics[i].PackedBioFlags & 0x01000000u) == 0) continue;
            uint entry = snap.Dir(i);
            if (entry == 0u) return false;
            uint lvl = entry >> 29;
            int baseId = (int)(entry & 0x03ffffffu);
            if (lvl == 0u)
            {
                if (snap.Edits != null && snap.Edits.TryGetValue(i, out var edit) && edit.Depths.Length == 16)
                {
                    for (int k = 0; k < 16; k++) depthsMeters[k] = Meter.Create(edit.Depths[k]);
                }
                else
                {
                    for (int k = 0; k < 16; k++) depthsMeters[k] = Meter.Create(snap.Cell(baseId + k).GeomY);
                }
            }
            else if (lvl == 1u)
            {
                Span<float> qh = stackalloc float[4];
                if (snap.Edits != null && snap.Edits.TryGetValue(i, out var edit) && edit.Depths.Length == 4)
                    edit.Depths.AsSpan().CopyTo(qh);
                else
                    for (int q = 0; q < 4; q++) qh[q] = snap.Cell(baseId + q).GeomY;
                for (int k = 0; k < 16; k++)
                {
                    int q = ((k >> 2) & 2) | ((k & 3) >> 1);
                    depthsMeters[k] = Meter.Create(qh[q]);
                }
            }
            else
            {
                Meter h = Meter.Create(snap.Dynamic(i).SurfaceDepth);
                for (int k = 0; k < 16; k++) depthsMeters[k] = h;
            }
            return true;
        }
        return false;
    }
}
