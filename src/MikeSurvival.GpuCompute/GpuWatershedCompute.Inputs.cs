using System;
using System.Numerics;
using System.Runtime.InteropServices;
using MikeSurvival.Model;

namespace MikeSurvival.GpuCompute;

public sealed partial class GpuWatershedCompute : ISurfaceWaterColumns
{
    public Meter SampleSurfaceIceMeters(Meter xMeters, Meter zMeters)
        => SampleResident(xMeters,zMeters,out var cell) ? Meter.Create(cell.Ice) : Meter.Zero;

    // Player inputs must read current displacements even before publication.
    private void ReadBedPatch(ResidentSubBasin b, int i, BasinSnapshot? page, Span<float> changes)
    {
        int slot=page?.BedIndex(2*b.CellCount+i) ??
            BitConverter.ToInt32(_vk!.BufferGetData(b.BufBedDelta!,4UL*(ulong)(2*b.CellCount+i),4));
        int offset=3*b.CellCount+1+16*(slot-1);
        if (slot == 0) changes.Clear();
        else if (page != null)
            for (int k = 0; k < 16; k++) changes[k] = page.Bed(offset+k);
        else _vk!.BufferGetData(b.BufBedDelta!, 4UL*(ulong)offset, MemoryMarshal.AsBytes(changes));
    }

    private void ChangeCover(ResidentSubBasin b, int i, float change, BasinSnapshot? page)
    {
        int p = b.Profiles.Length == 1 ? 0 : (int)b.Profiles[i];
        if (p == 0)
        {
            float mean = page?.Bed(i) ?? BitConverter.ToSingle(_vk!.BufferGetData(b.BufBedDelta!,4UL*(ulong)i,4));
            b.CpuStatics[i].Regolith = Math.Max(-mean, b.CpuStatics[i].Regolith + change);
            return;
        }

        Span<float> changes = stackalloc float[16];
        ReadBedPatch(b, i, page, changes);
        var cover = ChannelHypsometry.Cover(b.Profiles, p);
        for (int k = 0; k < 16; k++) cover[k] = Math.Max(-changes[k], cover[k] + change);
        b.CpuStatics[i].Regolith = ChannelHypsometry.MeanCover(cover);
        if (page != null) return; // Uploaded from the edited profile on reactivation.

        // Look up this parent's sparse rank without retaining a second directory.
        Span<uint> group = stackalloc uint[2];
        _vk!.BufferGetData(b.BufProfiles!, 4UL*(1u + 2u*((uint)i >> 5)), MemoryMarshal.AsBytes(group));
        int ordinal = (int)group[1] + BitOperations.PopCount(group[0] & ((1u << (i & 31)) - 1u));
        int offset = ChannelHypsometry.DeviceCoverOffset(b.CellCount, ordinal);
        _vk.BufferUpdate(b.BufProfiles!, 4UL*(ulong)offset, MemoryMarshal.AsBytes(cover));
    }

    private double FillDepth(ResidentSubBasin b,int i,double level,BasinSnapshot? page)
    {
        Span<float> changes = stackalloc float[16];
        ReadBedPatch(b, i, page, changes);
        double sum=0;
        for(int k=0;k<16;k++)
            sum+=Math.Max(0,level-BedOffset(b,i,k)-changes[k]);
        return sum/16;
    }

    public bool ApplyWaterDepth2m(Meter xMeters, Meter zMeters, Meter depthMeters,
        Meter? targetAslMeters, Fraction coverageFrac)
    {
        var input = targetAslMeters.HasValue
            ? new WaterColumnInput(WaterInputKind.Fill,xMeters,zMeters,targetAslMeters.Value,coverageFrac)
            : new WaterColumnInput(WaterInputKind.Liquid,xMeters,zMeters,depthMeters);
        return ApplySingleInput(input);
    }

    private void ChangeLiquid(ResidentSubBasin b, BasinSnapshot? state, byte[]? flags,
        int i, int tile, WaterColumnInput input)
    {
        ulong offset = (ulong)i*(ulong)Marshal.SizeOf<GpuDynCell>() + 2*sizeof(float);
        float before = state != null ? state.Dynamic(i).SurfaceDepth
            : BitConverter.ToSingle(_vk!.BufferGetData(b.BufDyn[b.CurrBuf]!, (ulong)offset,4),0);
        double add = input.HeightMeters.Meters().ToDisplayDouble();
        if (input.Kind == WaterInputKind.Fill)
        {
            double surface = add;
            double target = FillDepth(b,i,surface-b.CpuStatics[i].Elev,state);
            add = Math.Max(0,target-before)*input.CoverageFrac.ToDisplayDouble();
        }
        float after = (float)Math.Max(0, before + add);
        // Resolve edits in order. A withdrawal followed by an addition
        // is not equivalent to scaling by their net volume.
        uint entry = state?.Dir(i) ?? BitConverter.ToUInt32(_vk!.BufferGetData(b.BufDir[b.ActiveBank]!, 4UL * (ulong)i, 4), 0);
        Span<float> depths = stackalloc float[16];
        int editCount = 0;
        if (entry != 0u && after != before)
        {
            uint lvl = entry >> 29;
            int baseId = (int)(entry & 0x03ffffffu);
            if (lvl == 0u)
            {
                editCount = 16;
                ReadCellDepths(b, state, i, baseId, 16, depths[..16]);
                for (int k = 0; k < 16; k++)
                    depths[k] = after < before ? (before > 0f ? depths[k] * (after / before) : 0f) : depths[k] + (after - before);
                after = KahanMean16(depths[..16]);
                if (state == null) WriteCellDepths(b, baseId, depths[..16]);
            }
            else if (lvl == 1u)
            {
                editCount = 4;
                ReadCellDepths(b, state, i, baseId, 4, depths[..4]);
                for (int k = 0; k < 4; k++)
                    depths[k] = after < before ? (before > 0f ? depths[k] * (after / before) : 0f) : depths[k] + (after - before);
                after = 0.25f * ((depths[0] + depths[1]) + (depths[2] + depths[3]));
                if (state == null) WriteCellDepths(b, baseId, depths[..4]);
            }
            else if (lvl == 2u)
            {
                editCount = 1;
                depths[0] = after;
                if (state == null) WriteCellDepths(b, baseId, depths[..1]);
            }
            // For L3..L5 supercells, BufDyn[CurrBuf].SurfaceDepth (or DepthEdit.Mean) carries
            // the per-parent edit immediately without mutating sibling parents; next routing initMode reconciles.
        }
        if (state != null)
        {
            if (before == after) return;
            System.Collections.Generic.Dictionary<int, DepthEdit> edits = state.Edits == null ? new() : new(state.Edits);
            edits[i] = new DepthEdit(after, editCount == 0 ? [] : depths[..editCount].ToArray());
            _pages[b.Descriptor.Id] = (state with { Edits = edits }, flags!, _pages[b.Descriptor.Id].Loss);
            MemoryMarshal.Cast<byte, uint>(flags.AsSpan())[tile] |= 5u;
        }
        else
        {
            b.Published = null;
            _vk!.BufferUpdate(b.BufDyn[b.CurrBuf]!, offset, BitConverter.GetBytes(after));
            _vk.BufferUpdate(b.BufTileFlags!, (ulong)tile * 4, BitConverter.GetBytes(5u));
        }
    }

    private void ReadCellDepths(ResidentSubBasin b, BasinSnapshot? state, int parentIdx, int baseId, int count, Span<float> dst)
    {
        if (state != null)
        {
            if (state.Edits != null && state.Edits.TryGetValue(parentIdx, out var prev) && prev.Depths.Length == count)
            {
                prev.Depths.AsSpan().CopyTo(dst);
                return;
            }
            for (int k = 0; k < count; k++)
                dst[k] = state.Cell(baseId + k).GeomY;
            return;
        }
        Span<GpuAmrCell> cells = stackalloc GpuAmrCell[count];
        _vk!.BufferGetData(b.BufCells[b.ActiveBank]!, AmrCellBytes * (ulong)baseId, MemoryMarshal.AsBytes(cells));
        for (int k = 0; k < count; k++)
            dst[k] = cells[k].GeomY;
    }

    private void WriteCellDepths(ResidentSubBasin b, int baseId, ReadOnlySpan<float> src)
    {
        var vk = _vk!;
        var buf = b.BufCells[b.ActiveBank]!;
        for (int k = 0; k < src.Length; k++)
        {
            float hk = src[k];
            vk.BufferUpdate(buf, AmrCellBytes * (ulong)(baseId + k) + 4UL,
                MemoryMarshal.AsBytes(MemoryMarshal.CreateReadOnlySpan(ref hk, 1)));
        }
    }

    private sealed record DepthEdit(float Mean, float[] Depths);

    private void RestoreDepthEdits(ResidentSubBasin b, BasinSnapshot state)
    {
        if (state.Edits == null) return;
        foreach (var (i, edit) in state.Edits)
        {
            ulong offset = (ulong)i * (ulong)Marshal.SizeOf<GpuDynCell>() + 2 * sizeof(float);
            foreach (var bank in b.BufDyn)
                _vk!.BufferUpdate(bank!, offset, BitConverter.GetBytes(edit.Mean));
            if (edit.Depths.Length != 0)
            {
                uint entry = state.Dir(i);
                if (entry != 0u && (entry >> 29) <= 2u)
                    WriteCellDepths(b, (int)(entry & 0x03ffffffu), edit.Depths);
            }
        }
    }
}
