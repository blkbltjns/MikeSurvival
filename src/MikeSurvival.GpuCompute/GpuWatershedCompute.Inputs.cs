using System;
using System.Runtime.InteropServices;
using MikeSurvival.Model;

namespace MikeSurvival.GpuCompute;

public sealed partial class GpuWatershedCompute : ISurfaceWaterColumns
{
    public Meter SampleSurfaceIceMeters(Meter xMeters, Meter zMeters)
        => SampleResident(xMeters,zMeters,out var cell) ? Meter.Create(cell.Ice) : Meter.Zero;

    private float ReadBedChange(ResidentSubBasin b,int i)
        => _pages.TryGetValue(b.Descriptor.Id,out var page)
            ? page.State.Bed(i)
            : BitConverter.ToSingle(_vk!.BufferGetData(b.BufBedDelta!,(ulong)i*4,4),0);

    private double FillDepth(ResidentSubBasin b,int i,double level)
    {
        // A player edit can target a paged basin or an unpublished resident one.
        var page=_pages.TryGetValue(b.Descriptor.Id,out var saved) ? saved.State : null;
        int slot=page?.BedIndex(2*b.CellCount+i) ??
            BitConverter.ToInt32(_vk!.BufferGetData(b.BufBedDelta!,4UL*(ulong)(2*b.CellCount+i),4));
        int offset=3*b.CellCount+1+16*(slot-1);
        var changes=slot==0 || page!=null ? ReadOnlySpan<float>.Empty :
            MemoryMarshal.Cast<byte,float>(_vk!.BufferGetData(b.BufBedDelta!,4UL*(ulong)offset,64).AsSpan());
        double sum=0;
        for(int k=0;k<16;k++)
            sum+=Math.Max(0,level-BedOffset(b,i,k)-(slot==0 ? 0 : page?.Bed(offset+k) ?? changes[k]));
        return sum/16;
    }

    public bool ApplyWaterDepth2m(Meter xMeters, Meter zMeters, Meter depthMeters,
        Meter? targetAslMeters, Fraction coverageFrac)
    {
        return RunOnGpuThread(() =>
        {
            foreach (var b in _residentBasins.Values)
                if (MayEdit(b) && Apply(b,null,null)) return true;
            if (_activeOnly) return false;
            foreach (var page in _pages.Values)
                if (Apply(page.State.Basin,page.State,page.Tiles)) return true;
            return false;
        });

        bool Apply(ResidentSubBasin b,BasinSnapshot? state,byte[]? flags)
        {
            if (!b.Descriptor.TryWorldToCell(xMeters,zMeters,out int x,out int z)) return false;
            int i = b.PublishPack(z*b.Width+x);
            if (i < 0 || (b.CpuStatics[i].PackedBioFlags & 0x01000000u)==0u) return false;
            ulong offset = (ulong)i*(ulong)Marshal.SizeOf<GpuDynCell>() + 2*sizeof(float);
            float before = state != null ? state.Dynamic(i).SurfaceDepth
                : BitConverter.ToSingle(_vk!.BufferGetData(b.BufDyn[b.CurrBuf]!, (ulong)offset,4),0);
            double add = depthMeters.Meters().ToDisplayDouble();
            if (targetAslMeters.HasValue)
            {
                double surface = targetAslMeters.Value.Meters().ToDisplayDouble();
                double target = FillDepth(b,i,surface-b.CpuStatics[i].Elev);
                add = Math.Max(0,target-before)*coverageFrac.ToDisplayDouble();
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
            int tile = (z >> 4) * b.TilesX + (x >> 4);
            _editedBasins.Add(b.Descriptor.Id);
            if (state != null)
            {
                if (before == after) return true;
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
            return true;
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
