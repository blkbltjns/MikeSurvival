using System;
using System.Runtime.InteropServices;

namespace MikeSurvival.GpuCompute;

public sealed partial class GpuWatershedCompute
{
    [StructLayout(LayoutKind.Sequential)]
    private struct ReclassPush
    {
        public uint StageArg;
        public uint ModeFlags;
        public uint CurrentTick;
    }

    [StructLayout(LayoutKind.Sequential)]
    private struct SurfaceUtilPush
    {
        public uint TickIndex;
        public uint SyncFlags;
    }

    private static (uint WgX, uint WgY) Grid1D(uint count, uint groupSize = 128u)
    {
        if (count == 0u)
            return (0u, 1u);
        uint groups = (count + groupSize - 1u) / groupSize;
        uint wgY = (groups + 65534u) / 65535u;
        uint wgX = (groups + wgY - 1u) / wgY;
        return (wgX, wgY);
    }

    private void Dispatch1D(uint count, uint groupSize = 128u)
    {
        if (count == 0u)
            return;
        var (wgX, wgY) = Grid1D(count, groupSize);
        _vk!.Dispatch(wgX, wgY, 1u);
    }

    private GpuAdaptiveControl ReadAdaptiveControl(ResidentSubBasin b)
    {
        GpuAdaptiveControl ctrl = default;
        _vk!.BufferGetData(b.BufAdaptiveCtrl!, 0UL, MemoryMarshal.AsBytes(MemoryMarshal.CreateSpan(ref ctrl, 1)));
        return ctrl;
    }

    private GpuAdaptiveControl SubmitAndReadAdaptiveControl(ResidentSubBasin b)
    {
        GpuAdaptiveControl ctrl = default;
        _vk!.SubmitAndReadBuffer(b.BufAdaptiveCtrl!, 0UL, MemoryMarshal.AsBytes(MemoryMarshal.CreateSpan(ref ctrl, 1)));
        return ctrl;
    }

    private static void CheckAdaptiveOverflow(in GpuAdaptiveControl ctrl)
    {
        if (ctrl.Ticks == uint.MaxValue)
            throw new InvalidOperationException("Hydraulic clock exceeded representable tick count.");
        if ((ctrl.OverflowFlags & OverflowFlagBedPool) != 0u)
            throw new InsufficientMemoryException("Mobile bed patch pool exhausted available storage slots.");
        if ((ctrl.OverflowFlags & OverflowFlagBedDonor) != 0u)
            throw new InsufficientMemoryException("Mobile bed donor strip capacity exceeded.");
    }

    private uint BuildActiveTileList(ResidentSubBasin b)
    {
        VulkanComputeDevice vk = _vk!;
        vk.BufferClear(b.BufTileList!, 0UL, 4UL);
        vk.ComputeListBegin();
        vk.BindPipeline(_pipelineBuildTiles!);
        vk.BindDescriptorSet(b.DescriptorSetBuildTiles!);
        vk.Dispatch((uint)((b.TilesX + 15) >> 4), (uint)((b.TilesZ + 15) >> 4), 1u);
        Span<byte> activeCountBytes = stackalloc byte[4];
        vk.SubmitAndReadBuffer(b.BufTileList!, 0UL, activeCountBytes);
        return BitConverter.ToUInt32(activeCountBytes);
    }

    private void RecordReclassifyEval(
        ResidentSubBasin b,
        bool initMode,
        bool firstWindow,
        uint currentTick,
        uint maxLevel,
        uint activeTileCount = 0u)
    {
        var vk = _vk!;
        var recSet = b.ReclassifyDescriptor(b.ActiveBank, b.CurrBuf);
        uint parentCount = (uint)b.CellCount;
        uint modeFlags = (initMode ? 1u : 0u) | (firstWindow ? 2u : 0u);
        var push = new ReclassPush { StageArg = (uint)ReclassEvalPrepMode.ResetEval, ModeFlags = modeFlags, CurrentTick = currentTick };

        // EvalPrep (ResetEval): reset eval counters & bump 8x8 block stamp epoch.
        vk.BindPipeline(_pipelineReclassEval[(int)ReclassEvalStage.EvalPrep]!);
        vk.BindDescriptorSet(recSet);
        vk.PushConstants(MemoryMarshal.AsBytes(MemoryMarshal.CreateReadOnlySpan(ref push, 1)));
        vk.Dispatch(1u, 1u, 1u);
        vk.ComputeListAddBarrier();

        // Snapshot: parent spatial level + per-subcell traction stats + mark candidate 8x8 blocks.
        // First initMode scans all parents once to establish dry state across the whole basin;
        // subsequent initModes scan only active+halo 16x16 tiles (BufTileList); mid-window scans reclassParents[].
        bool sparseInit = initMode && b.ParentClassInitialized && activeTileCount > 0u
            && (ulong)activeTileCount * 256UL < (ulong)parentCount;
        push.StageArg = sparseInit ? 1u : 0u;
        vk.BindPipeline(_pipelineReclassEval[(int)ReclassEvalStage.Snapshot]!);
        vk.BindDescriptorSet(recSet);
        vk.PushConstants(MemoryMarshal.AsBytes(MemoryMarshal.CreateReadOnlySpan(ref push, 1)));
        if (initMode)
        {
            if (sparseInit)
            {
                Dispatch1D(activeTileCount * 256u, 128u);
            }
            else
            {
                Dispatch1D(parentCount, 128u);
                b.ParentClassInitialized = true;
            }
            vk.ComputeListAddBarrier();
        }
        else
        {
            vk.DispatchIndirect(b.BufReclassCtrl!, ReclassParentDispOffset);
            vk.ComputeListAddBarrier(afterIndirect: true);
        }

        // EvalPrep (PackBlockDisp): pack blockDisp from blockCount & reset parentCount/superBlockCount.
        push.StageArg = (uint)ReclassEvalPrepMode.PackBlockDisp;
        vk.BindPipeline(_pipelineReclassEval[(int)ReclassEvalStage.EvalPrep]!);
        vk.BindDescriptorSet(recSet);
        vk.PushConstants(MemoryMarshal.AsBytes(MemoryMarshal.CreateReadOnlySpan(ref push, 1)));
        vk.Dispatch(1u, 1u, 1u);
        vk.ComputeListAddBarrier();

        // Refine the initial tick before distributing interval inputs,
        // so dyadic wave refinement matches a directly requested finer clock bit-for-bit.
        if (initMode)
        {
            var prepPush = new SurfaceUtilPush { TickIndex = 0u, SyncFlags = 0u };
            vk.BindPipeline(_pipelineSurfaceUtils[(int)SurfaceUtilPhase.WaveClockPrep]!);
            vk.BindDescriptorSet(b.SurfaceFlowDescriptor(b.ActiveBank, b.CurrBuf));
            vk.PushConstants(MemoryMarshal.AsBytes(MemoryMarshal.CreateReadOnlySpan(ref prepPush, 1)));
            vk.Dispatch(1u, 1u, 1u);
            vk.ComputeListAddBarrier();
        }

        // ReclassEvalStage.WetPromote (8x8 blocks): wet-parent grain mobilization, Fast Variation & bank sill guard -> stateB.
        push.StageArg = 0u;
        vk.BindPipeline(_pipelineReclassEval[(int)ReclassEvalStage.WetPromote]!);
        vk.BindDescriptorSet(recSet);
        vk.PushConstants(MemoryMarshal.AsBytes(MemoryMarshal.CreateReadOnlySpan(ref push, 1)));
        vk.DispatchIndirect(b.BufReclassCtrl!, ReclassBlockDispOffset);
        vk.ComputeListAddBarrier(afterIndirect: true);

        // ReclassEvalStage.DryCollarAndCompact (8x8 blocks): Ring-1/2 dry-collar admission reading post-promotion stateB -> stateA + reclassParents[].
        vk.BindPipeline(_pipelineReclassEval[(int)ReclassEvalStage.DryCollarAndCompact]!);
        vk.BindDescriptorSet(recSet);
        vk.PushConstants(MemoryMarshal.AsBytes(MemoryMarshal.CreateReadOnlySpan(ref push, 1)));
        vk.DispatchIndirect(b.BufReclassCtrl!, ReclassBlockDispOffset);
        vk.ComputeListAddBarrier(afterIndirect: true);

        // EvalPrep (PackParentDisp): pack parentDisp from parentCount.
        push.StageArg = (uint)ReclassEvalPrepMode.PackParentDisp;
        vk.BindPipeline(_pipelineReclassEval[(int)ReclassEvalStage.EvalPrep]!);
        vk.BindDescriptorSet(recSet);
        vk.PushConstants(MemoryMarshal.AsBytes(MemoryMarshal.CreateReadOnlySpan(ref push, 1)));
        vk.Dispatch(1u, 1u, 1u);
        vk.ComputeListAddBarrier();

        // MergeUp (8x8 blocks): quadtree spatial merge-up (W2..W5) -> stateA + compact superBlocks8[].
        push.StageArg = 0u;
        vk.BindPipeline(_pipelineReclassEval[(int)ReclassEvalStage.MergeUp]!);
        vk.BindDescriptorSet(recSet);
        vk.PushConstants(MemoryMarshal.AsBytes(MemoryMarshal.CreateReadOnlySpan(ref push, 1)));
        vk.DispatchIndirect(b.BufReclassCtrl!, ReclassBlockDispOffset);
        vk.ComputeListAddBarrier(afterIndirect: true);

        // EvalPrep (PackSuperAndBalance): pack superBlockDisp & initialize 2:1 balance indirects.
        push.StageArg = (uint)ReclassEvalPrepMode.PackSuperAndBalance;
        vk.BindPipeline(_pipelineReclassEval[(int)ReclassEvalStage.EvalPrep]!);
        vk.BindDescriptorSet(recSet);
        vk.PushConstants(MemoryMarshal.AsBytes(MemoryMarshal.CreateReadOnlySpan(ref push, 1)));
        vk.Dispatch(1u, 1u, 1u);
        vk.ComputeListAddBarrier();

        // Balance2to1 + SuperBlockSync: 4 iterations is complete for maxLevel <= 5 (even -> ends on stateA).
        uint spatialIters = maxLevel >= 3u ? 4u : (maxLevel >= 1u ? 2u : 0u);
        for (uint it = 0u; it < spatialIters; it++)
        {
            uint parity = it & 1u;
            push.StageArg = parity;
            vk.BindPipeline(_pipelineReclassEval[(int)ReclassEvalStage.Balance2to1]!);
            vk.BindDescriptorSet(recSet);
            vk.PushConstants(MemoryMarshal.AsBytes(MemoryMarshal.CreateReadOnlySpan(ref push, 1)));
            vk.DispatchIndirect(b.BufReclassCtrl!, ReclassBalParentDispOffset);
            vk.ComputeListAddBarrier(afterIndirect: maxLevel < 3u);

            if (maxLevel >= 3u)
            {
                push.StageArg = parity;
                vk.BindPipeline(_pipelineReclassEval[(int)ReclassEvalStage.SuperBlockSync]!);
                vk.BindDescriptorSet(recSet);
                vk.PushConstants(MemoryMarshal.AsBytes(MemoryMarshal.CreateReadOnlySpan(ref push, 1)));
                vk.DispatchIndirect(b.BufReclassCtrl!, ReclassBalSuperBlockDispOffset);
                vk.ComputeListAddBarrier(afterIndirect: true);
            }

            if (it + 1u < spatialIters)
            {
                push.StageArg = (uint)ReclassEvalPrepMode.UpdateBalanceLoop;
                vk.BindPipeline(_pipelineReclassEval[(int)ReclassEvalStage.EvalPrep]!);
                vk.BindDescriptorSet(recSet);
                vk.PushConstants(MemoryMarshal.AsBytes(MemoryMarshal.CreateReadOnlySpan(ref push, 1)));
                vk.Dispatch(1u, 1u, 1u);
                vk.ComputeListAddBarrier();
            }
        }

        // DirtyCheck: workgroup-reduced activeParents, changedParents & totalCellsNeeded.
        push.StageArg = 0u;
        vk.BindPipeline(_pipelineReclassEval[(int)ReclassEvalStage.DirtyCheck]!);
        vk.BindDescriptorSet(recSet);
        vk.PushConstants(MemoryMarshal.AsBytes(MemoryMarshal.CreateReadOnlySpan(ref push, 1)));
        vk.DispatchIndirect(b.BufReclassCtrl!, ReclassParentDispOffset);
        vk.ComputeListAddBarrier(afterIndirect: true);
    }

    private void RecordReclassifyRebuild(
        ResidentSubBasin b,
        bool initMode,
        bool firstWindow,
        uint currentTick)
    {
        var vk = _vk!;
        var recSet = b.ReclassifyDescriptor(b.ActiveBank, b.CurrBuf);
        uint modeFlags = (initMode ? 1u : 0u) | (firstWindow ? 2u : 0u);
        var push = new ReclassPush { StageArg = 0u, ModeFlags = modeFlags, CurrentTick = currentTick };
        ReadOnlySpan<byte> pushBytes = MemoryMarshal.AsBytes(MemoryMarshal.CreateReadOnlySpan(ref push, 1));

        // RebuildPrep: reset output histogram & counters.
        vk.BindPipeline(_pipelineReclassRebuild[(int)ReclassRebuildStage.RebuildPrep]!);
        vk.BindDescriptorSet(recSet);
        vk.PushConstants(pushBytes);
        vk.Dispatch(1u, 1u, 1u);
        vk.ComputeListAddBarrier();

        // CountLevels: count active cells per level W0..W5, W0/W1 fine parents, and erodible W0 parents.
        vk.BindPipeline(_pipelineReclassRebuild[(int)ReclassRebuildStage.CountLevels]!);
        vk.BindDescriptorSet(recSet);
        vk.PushConstants(pushBytes);
        vk.DispatchIndirect(b.BufReclassCtrl!, ReclassParentDispOffset);
        vk.ComputeListAddBarrier();

        // BuildIndirect: set indirect dispatches for state transfer, surface flow, and soil reduce.
        vk.BindPipeline(_pipelineReclassRebuild[(int)ReclassRebuildStage.BuildIndirect]!);
        vk.BindDescriptorSet(recSet);
        vk.PushConstants(pushBytes);
        vk.Dispatch(1u, 1u, 1u);
        vk.ComputeListAddBarrier();

        // AllocateCells: allocate cellsNext[], pack dirNext[], scatter fineParents[], activateSupply.
        vk.BindPipeline(_pipelineReclassRebuild[(int)ReclassRebuildStage.AllocateCells]!);
        vk.BindDescriptorSet(recSet);
        vk.PushConstants(pushBytes);
        vk.DispatchIndirect(b.BufReclassCtrl!, ReclassParentDispOffset);
        vk.ComputeListAddBarrier();

        // TransferState: volume-conserving depth/carry & symmetric momentum transfer.
        vk.BindPipeline(_pipelineReclassRebuild[(int)ReclassRebuildStage.TransferState]!);
        vk.BindDescriptorSet(recSet);
        vk.PushConstants(pushBytes);
        vk.DispatchIndirect(b.BufAdaptiveCtrl!, SurfaceFlowDispOffset);
        vk.ComputeListAddBarrier(afterIndirect: true);

        // CleanupOldBank: zero old dirCur[] bank & reset retired ParentClass entries (0 B push).
        vk.BindPipeline(_pipelineReclassCleanup[(int)ReclassCleanupStage.CleanupOldBank]!);
        vk.BindDescriptorSet(recSet);
        vk.DispatchIndirect(b.BufReclassCtrl!, ReclassParentDispOffset);
        vk.ComputeListAddBarrier(afterIndirect: true);
    }

    private void RecordSyncToDyn(ResidentSubBasin b, uint executedTicks)
    {
        var vk = _vk!;
        var surfaceSet = b.SurfaceFlowDescriptor(b.ActiveBank, b.CurrBuf);

        // Pass 0: read active cells & ParentWork, write BufDyn[CurrBuf] & tile_active (resets activeParents = 0).
        var push0 = new SurfaceUtilPush { TickIndex = executedTicks, SyncFlags = 0u };
        vk.BindPipeline(_pipelineSurfaceUtils[(int)SurfaceUtilPhase.SyncToDyn]!);
        vk.BindDescriptorSet(surfaceSet);
        vk.PushConstants(MemoryMarshal.AsBytes(MemoryMarshal.CreateReadOnlySpan(ref push0, 1)));
        vk.DispatchIndirect(b.BufReclassCtrl!, ReclassParentDispOffset);
        vk.ComputeListAddBarrier();

        // Pass 1: race-free dry retirement in BufCellDirectory[ActiveBank] and count remaining wet parents.
        var push1 = new SurfaceUtilPush { TickIndex = executedTicks, SyncFlags = 1u };
        vk.BindPipeline(_pipelineSurfaceUtils[(int)SurfaceUtilPhase.SyncToDyn]!);
        vk.BindDescriptorSet(surfaceSet);
        vk.PushConstants(MemoryMarshal.AsBytes(MemoryMarshal.CreateReadOnlySpan(ref push1, 1)));
        vk.DispatchIndirect(b.BufReclassCtrl!, ReclassParentDispOffset);
        vk.ComputeListAddBarrier(afterIndirect: true);

        // Pass 2: reset ParentClass to dry for every retired parent so sparse initMode never sees stale entries.
        vk.BindPipeline(_pipelineReclassCleanup[(int)ReclassCleanupStage.CleanupRetiredWindowEnd]!);
        vk.BindDescriptorSet(b.ReclassifyDescriptor(b.ActiveBank, b.CurrBuf));
        vk.DispatchIndirect(b.BufReclassCtrl!, ReclassParentDispOffset);
        vk.ComputeListAddBarrier(afterIndirect: true);
    }
}
