using System;
using System.Collections.Generic;
using System.Numerics;
using System.Runtime.InteropServices;
using MikeSurvival.Model;

namespace MikeSurvival.GpuCompute;

public sealed partial class GpuWatershedCompute
{
    // Player inputs must read current mobile-bed displacements even before publication.
    private void ReadBedPatch(ResidentSubBasin b, int parentIndex, BasinSnapshot? page, Span<float> changes)
    {
        int slotWordIdx = BedDeltaLayout.PatchSlotWordIndex(b.CellCount, parentIndex);
        int slot = page?.BedWord(slotWordIdx)
            ?? BitConverter.ToInt32(_vk!.BufferGetData(b.BufBedDelta!, 4UL * (ulong)slotWordIdx, 4UL));
        if (slot == 0)
        {
            changes.Clear();
            return;
        }
        int patchStartWord = BedDeltaLayout.PatchSubcellWordIndex(b.CellCount, slot, 0);
        if (page != null)
        {
            for (int k = 0; k < 16; k++)
                changes[k] = page.BedFloat(patchStartWord + k);
        }
        else
        {
            _vk!.BufferGetData(b.BufBedDelta!, 4UL * (ulong)patchStartWord, MemoryMarshal.AsBytes(changes));
        }
    }

    private void ChangeCover(ResidentSubBasin b, int parentIndex, float changeMeters, BasinSnapshot? page)
    {
        int profileOffset = b.Profiles.Length == 1 ? 0 : (int)b.Profiles[parentIndex];
        if (profileOffset == 0)
        {
            float mean = page?.BedMeanMeters(parentIndex)
                ?? BitConverter.ToSingle(_vk!.BufferGetData(b.BufBedDelta!, 4UL * (ulong)parentIndex, 4UL));
            b.CpuStatics[parentIndex].RegolithDepthMeters = Math.Max(-mean, b.CpuStatics[parentIndex].RegolithDepthMeters + changeMeters);
            return;
        }

        Span<float> changes = stackalloc float[16];
        ReadBedPatch(b, parentIndex, page, changes);
        Span<float> cover = ChannelHypsometry.Cover(b.Profiles, profileOffset);
        for (int k = 0; k < 16; k++)
            cover[k] = Math.Max(-changes[k], cover[k] + changeMeters);
        b.CpuStatics[parentIndex].RegolithDepthMeters = ChannelHypsometry.MeanCover(cover);
        if (page != null)
            return; // Uploaded from the edited profile when restored to GPU.

        // Look up this parent's sparse rank without retaining a second directory.
        Span<uint> group = stackalloc uint[2];
        _vk!.BufferGetData(b.BufProfiles!, 4UL * (1u + 2u * ((uint)parentIndex >> 5)), MemoryMarshal.AsBytes(group));
        int ordinal = (int)group[1] + BitOperations.PopCount(group[0] & ((1u << (parentIndex & 31)) - 1u));
        int deviceOffset = ChannelHypsometry.DeviceCoverOffset(b.CellCount, ordinal);
        _vk.BufferUpdate(b.BufProfiles!, 4UL * (ulong)deviceOffset, MemoryMarshal.AsBytes(cover));
    }

    private double FillDepth(ResidentSubBasin b, int parentIndex, double relativeLevelMeters, BasinSnapshot? page)
    {
        Span<float> changes = stackalloc float[16];
        ReadBedPatch(b, parentIndex, page, changes);
        double sum = 0.0;
        for (int k = 0; k < 16; k++)
            sum += Math.Max(0.0, relativeLevelMeters - BedOffset(b, parentIndex, k) - changes[k]);
        return sum / 16.0;
    }

    /// <summary>
    /// Applies a single liquid depth or surface-stage fill edit on the GPU worker without forcing
    /// an immediate publication (call <see cref="PublishResidentHydrology"/> or <see cref="TryApplyInputs"/>
    /// to publish for concurrent readers).
    /// </summary>
    public bool ApplyWaterDepth2m(
        Meter xMeters,
        Meter zMeters,
        Meter depthMeters,
        Meter? targetAslMeters,
        Fraction coverageFrac)
    {
        var input = targetAslMeters.HasValue
            ? WaterColumnInput.FillToSurfaceAsl(xMeters, zMeters, targetAslMeters.Value, coverageFrac)
            : WaterColumnInput.LiquidDelta(xMeters, zMeters, depthMeters);
        return ApplySingleInput(input);
    }

    private void ChangeLiquid(
        ResidentSubBasin b,
        BasinSnapshot? state,
        byte[]? flags,
        int parentIndex,
        int tile,
        WaterColumnInput input)
    {
        ulong depthOffsetBytes = (ulong)parentIndex * (ulong)Marshal.SizeOf<GpuDynCell>() + 2 * sizeof(float);
        float before = state != null
            ? state.Dynamic(parentIndex).SurfaceDepth
            : BitConverter.ToSingle(_vk!.BufferGetData(b.BufDyn[b.CurrBuf]!, depthOffsetBytes, 4UL), 0);

        double add;
        if (input.Kind == WaterInputKind.Fill)
        {
            double surface = input.TargetAslMeters.GetValueOrDefault().Meters().ToDisplayDouble();
            double target = FillDepth(b, parentIndex, surface - b.CpuStatics[parentIndex].ElevAslMeters, state);
            add = Math.Max(0.0, target - before) * input.CoverageFrac.ToDisplayDouble();
        }
        else
        {
            add = input.DeltaMeters.Meters().ToDisplayDouble();
        }

        float after = (float)Math.Max(0.0, before + add);
        bool drainedToZero = after <= 0f;

        // Resolve edits in order: a withdrawal followed by an addition is not equivalent to net scaling.
        uint entry = state?.Dir(parentIndex)
            ?? BitConverter.ToUInt32(_vk!.BufferGetData(b.BufCellDirectory[b.ActiveBank]!, 4UL * (ulong)parentIndex, 4UL), 0);
        Span<float> depths = stackalloc float[16];
        int editCount = 0;

        if (entry != 0u && (after != before || drainedToZero))
        {
            uint lvl = entry >> DirLevelShift;
            int baseId = (int)(entry & DirBaseIdMask);
            if (lvl == 0u)
            {
                editCount = 16;
                if (drainedToZero)
                {
                    depths[..16].Clear();
                    after = 0f;
                }
                else
                {
                    ReadCellDepths(b, state, parentIndex, baseId, 16, depths[..16]);
                    for (int k = 0; k < 16; k++)
                        depths[k] = after < before ? (before > 0f ? depths[k] * (after / before) : 0f) : depths[k] + (after - before);
                    after = KahanMean16(depths[..16]);
                }
                if (state == null)
                    WriteCellDepths(b, baseId, depths[..16], zeroMomentum: drainedToZero);
            }
            else if (lvl == 1u)
            {
                editCount = 4;
                if (drainedToZero)
                {
                    depths[..4].Clear();
                    after = 0f;
                }
                else
                {
                    ReadCellDepths(b, state, parentIndex, baseId, 4, depths[..4]);
                    for (int k = 0; k < 4; k++)
                        depths[k] = after < before ? (before > 0f ? depths[k] * (after / before) : 0f) : depths[k] + (after - before);
                    after = 0.25f * ((depths[0] + depths[1]) + (depths[2] + depths[3]));
                }
                if (state == null)
                    WriteCellDepths(b, baseId, depths[..4], zeroMomentum: drainedToZero);
            }
            else if (lvl == 2u)
            {
                editCount = 1;
                depths[0] = drainedToZero ? 0f : after;
                if (state == null)
                    WriteCellDepths(b, baseId, depths[..1], zeroMomentum: drainedToZero);
            }
            // For W3..W5 supercells, BufDyn[CurrBuf].SurfaceDepth (or DepthEdit.Mean) carries
            // the per-parent edit immediately without mutating sibling parents; next routing initMode reconciles.
        }

        if (entry != 0u && drainedToZero)
            b.ParentClassInitialized = false;

        if (state != null)
        {
            if (before == after)
                return;
            var edits = state.Edits == null
                ? new Dictionary<int, DepthEdit>()
                : new Dictionary<int, DepthEdit>(state.Edits);
            edits[parentIndex] = new DepthEdit(after, editCount == 0 ? [] : depths[..editCount].ToArray());
            _pages[b.Descriptor.Id] = (state with { Edits = edits }, flags!, _pages[b.Descriptor.Id].Loss);
            MemoryMarshal.Cast<byte, uint>(flags.AsSpan())[tile] |= 5u;
        }
        else
        {
            b.Published = null;
            _liveView = null;
            _vk!.BufferUpdate(
                b.BufDyn[b.CurrBuf]!,
                depthOffsetBytes,
                MemoryMarshal.AsBytes(MemoryMarshal.CreateReadOnlySpan(ref after, 1)));
            if (drainedToZero)
            {
                ulong fluxOffsetBytes = (ulong)parentIndex * (ulong)Marshal.SizeOf<GpuDynCell>() + 4 * sizeof(float);
                Span<byte> zeroFlux = stackalloc byte[2 * sizeof(float)];
                _vk.BufferUpdate(b.BufDyn[b.CurrBuf]!, fluxOffsetBytes, zeroFlux);
            }
            uint wetInBasinTileFlag = 5u;
            _vk.BufferUpdate(
                b.BufTileFlags!,
                (ulong)tile * 4UL,
                MemoryMarshal.AsBytes(MemoryMarshal.CreateReadOnlySpan(ref wetInBasinTileFlag, 1)));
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
        Span<GpuAdaptiveSurfaceCell> cells = stackalloc GpuAdaptiveSurfaceCell[count];
        _vk!.BufferGetData(b.BufCells[b.ActiveBank]!, AdaptiveCellBytes * (ulong)baseId, MemoryMarshal.AsBytes(cells));
        for (int k = 0; k < count; k++)
            dst[k] = cells[k].GeomY;
    }

    private void WriteCellDepths(ResidentSubBasin b, int baseId, ReadOnlySpan<float> src, bool zeroMomentum)
    {
        var vk = _vk!;
        var buf = b.BufCells[b.ActiveBank]!;
        if (zeroMomentum)
        {
            // Zero depth, Kahan carry, shields excess, Flux[0..3], and Pred[0..3] (bytes 4..47)
            // so drained cells cannot retain phantom momentum into the next hydraulic step.
            Span<byte> zeroStateAndFlux = stackalloc byte[44];
            for (int k = 0; k < src.Length; k++)
                vk.BufferUpdate(buf, AdaptiveCellBytes * (ulong)(baseId + k) + 4UL, zeroStateAndFlux);
            return;
        }
        for (int k = 0; k < src.Length; k++)
        {
            float hk = src[k];
            vk.BufferUpdate(
                buf,
                AdaptiveCellBytes * (ulong)(baseId + k) + 4UL,
                MemoryMarshal.AsBytes(MemoryMarshal.CreateReadOnlySpan(ref hk, 1)));
        }
    }

    private sealed record DepthEdit(float Mean, float[] Depths);

    private void RestoreDepthEdits(ResidentSubBasin b, BasinSnapshot state)
    {
        if (state.Edits == null)
            return;
        Span<byte> zeroFlux = stackalloc byte[2 * sizeof(float)];
        foreach (var (parentIndex, edit) in state.Edits)
        {
            ulong cellOffsetBytes = (ulong)parentIndex * (ulong)Marshal.SizeOf<GpuDynCell>();
            ulong depthOffsetBytes = cellOffsetBytes + 2 * sizeof(float);
            float mean = edit.Mean;
            bool drainedToZero = mean <= 0f;
            foreach (var bank in b.BufDyn)
            {
                _vk!.BufferUpdate(
                    bank!,
                    depthOffsetBytes,
                    MemoryMarshal.AsBytes(MemoryMarshal.CreateReadOnlySpan(ref mean, 1)));
                if (drainedToZero)
                    _vk.BufferUpdate(bank!, cellOffsetBytes + 4 * sizeof(float), zeroFlux);
            }
            if (edit.Depths.Length != 0)
            {
                uint entry = state.Dir(parentIndex);
                if (entry != 0u && (entry >> DirLevelShift) <= 2u)
                    WriteCellDepths(b, (int)(entry & DirBaseIdMask), edit.Depths, zeroMomentum: drainedToZero);
            }
        }
    }
}
