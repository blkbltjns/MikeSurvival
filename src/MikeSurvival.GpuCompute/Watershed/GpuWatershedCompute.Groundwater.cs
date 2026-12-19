using System;
using System.Runtime.InteropServices;

namespace MikeSurvival.GpuCompute;

public sealed partial class GpuWatershedCompute
{
    private sealed partial class ResidentSubBasin
    {
        public float LastSeasonalGroundwaterSubstepSeconds;
    }

    [StructLayout(LayoutKind.Sequential)]
    private struct SeasonalGroundwaterPush
    {
        public uint SubstepIdx;
        public float SubstepDtSeconds;
    }

    // One Vulkan worker serializes groundwater trials. The first three
    // words also supply the next DispatchIndirect command.
    private VulkanComputeDevice.GpuBuffer? _groundClock;

    private static int EstimateGroundwaterDispatches(float secondsLeft, float substepSeconds, int maxBatch)
    {
        const double stagesPerDispatch = 4.0;
        if (maxBatch <= 1 || !(secondsLeft > 0f) || !(substepSeconds > 0f))
            return maxBatch;
        double needed = Math.Ceiling((double)secondsLeft / (stagesPerDispatch * substepSeconds)) + 1.0;
        if (needed >= maxBatch)
            return maxBatch;
        if (needed <= 1.0)
            return 1;
        return (int)needed;
    }

    private static int SeasonalSubstepCount(float intervalSeconds)
    {
        if (intervalSeconds <= 21600.0f)
            return Math.Max(1, (int)Math.Ceiling((double)intervalSeconds / 3600.0));
        return Math.Max(1, (int)Math.Ceiling((double)intervalSeconds / 5400.0));
    }

    // Manages its own compute lists and leaves no compute list open upon return.
    // Drained seasonal intervals run batched Fused_ClipCN substeps with a zero-cost
    // non-negativity guard (falling back to explicit dyadic trials if tripped);
    // live routed intervals run synchronous explicit Darcy trials.
    private float RecordGroundwaterPass(
        ResidentSubBasin b,
        int srcDyn,
        int dstDyn,
        bool seasonal,
        float intervalSeconds)
    {
        return seasonal
            ? RecordSeasonalGroundwaterPass(b, srcDyn, dstDyn, intervalSeconds)
            : RecordExplicitGroundwaterPass(b, srcDyn, dstDyn, seasonal: false, intervalSeconds);
    }

    private float RecordSeasonalGroundwaterPass(
        ResidentSubBasin b,
        int srcDyn,
        int dstDyn,
        float intervalSeconds)
    {
        VulkanComputeDevice vk = _vk!;
        var clock = _groundClock!;
        int substeps = SeasonalSubstepCount(intervalSeconds);
        float substepDtSeconds = intervalSeconds / substeps;
        uint gx = Math.Min(b.InBasinTileCount, 32768u);
        uint gy = (b.InBasinTileCount + 32767u) / 32768u;

        // Seed Steps = 1 (odd parity tells watershed_2m_vertical.glsl::groundwaterStateAt() to
        // read dyn_out.s0) and Invalid = 0 (clears the Fused_ClipCN non-negativity tripwire).
        ReadOnlySpan<uint> initClockTail = stackalloc uint[] { 1u, 0u };
        vk.BufferUpdate(clock, 24UL, MemoryMarshal.AsBytes(initClockTail));

        var ds = b.VerticalDescriptor(srcDyn, dstDyn);
        vk.ComputeListBegin();
        for (uint substepIdx = 0u; substepIdx < (uint)substeps; substepIdx++)
        {
            var push = new SeasonalGroundwaterPush
            {
                SubstepIdx = substepIdx,
                SubstepDtSeconds = substepDtSeconds,
            };
            ReadOnlySpan<byte> pushBytes = MemoryMarshal.AsBytes(MemoryMarshal.CreateReadOnlySpan(ref push, 1));

            vk.BindPipeline(_pipelineGwSeasonal[0]!);
            vk.BindDescriptorSet(ds);
            vk.PushConstants(pushBytes);
            vk.Dispatch(gx, gy, 1u);
            vk.ComputeListAddBarrier();

            vk.BindPipeline(_pipelineGwSeasonal[1]!);
            vk.BindDescriptorSet(ds);
            vk.PushConstants(pushBytes);
            vk.Dispatch(gx, gy, 1u);
            vk.ComputeListAddBarrier();
        }

        Span<byte> invalidFlagBytes = stackalloc byte[4];
        vk.SubmitAndReadBuffer(clock, 28UL, invalidFlagBytes);
        uint negFlag = BitConverter.ToUInt32(invalidFlagBytes);
        if (negFlag == 0u)
            return intervalSeconds;

        return RecordExplicitGroundwaterPass(b, srcDyn, dstDyn, seasonal: true, intervalSeconds);
    }

    // Manages its own compute lists and leaves no compute list open upon return.
    // Reads back only the 32-byte GroundTime clock between batches, never per-column stores.
    private float RecordExplicitGroundwaterPass(
        ResidentSubBasin b,
        int srcDyn,
        int dstDyn,
        bool seasonal,
        float intervalSeconds)
    {
        VulkanComputeDevice vk = _vk!;
        var clock = _groundClock!;
        var ds = b.VerticalDescriptor(srcDyn, dstDyn);

        // Enforce the 128M parent-trial cap per submission batch (design/hydrology-design.md).
        int maxBatch = Math.Clamp(
            (int)(128_000_000L / Math.Max(1L, (long)b.CellCount * (seasonal ? 4L : 1L))),
            1,
            seasonal ? 32 : 4);
        float hintSubstepSeconds = seasonal ? b.LastSeasonalGroundwaterSubstepSeconds : 0f;
        int dispatches = seasonal ? EstimateGroundwaterDispatches(intervalSeconds, hintSubstepSeconds, maxBatch) : 1;

        GroundwaterClockStage initStage = GroundwaterClockStage.Init;
        GroundwaterClockStage advanceStage = GroundwaterClockStage.Advance;
        ReadOnlySpan<byte> initPush = MemoryMarshal.AsBytes(MemoryMarshal.CreateReadOnlySpan(ref initStage, 1));
        ReadOnlySpan<byte> advancePush = MemoryMarshal.AsBytes(MemoryMarshal.CreateReadOnlySpan(ref advanceStage, 1));

        GpuGroundClock clockState = default;
        bool firstBatch = true;
        while (true)
        {
            if (firstBatch)
            {
                vk.BufferUpdate(clock, 20UL, MemoryMarshal.AsBytes(MemoryMarshal.CreateReadOnlySpan(ref hintSubstepSeconds, 1)));
                vk.ComputeListBegin();
                vk.BindPipeline(_pipelineGwClock!);
                vk.BindDescriptorSet(ds);
                vk.PushConstants(initPush);
                vk.Dispatch(1u, 1u, 1u);
                vk.ComputeListAddBarrier();
                firstBatch = false;
            }
            else
            {
                vk.ComputeListBegin();
            }

            for (int trial = 0; trial < dispatches; trial++)
            {
                vk.BindPipeline(_pipelineGwExplicit!);
                vk.BindDescriptorSet(ds);
                vk.DispatchIndirect(clock);
                vk.ComputeListAddBarrier(afterIndirect: true);

                vk.BindPipeline(_pipelineGwClock!);
                vk.BindDescriptorSet(ds);
                vk.PushConstants(advancePush);
                vk.Dispatch(1u, 1u, 1u);
                vk.ComputeListAddBarrier();
            }

            vk.SubmitAndReadBuffer(clock, 0UL, MemoryMarshal.AsBytes(MemoryMarshal.CreateSpan(ref clockState, 1)));
            if (clockState.Invalid != 0u)
                throw new InvalidOperationException("Groundwater integration exceeded the clock's representable resolution.");
            if (!(clockState.SecondsLeft >= 0f))
                throw new InvalidOperationException($"Groundwater clock produced non-finite or negative remaining seconds ({clockState.SecondsLeft}).");

            bool complete = clockState.SecondsLeft == 0f;
            float acceptedSeconds = seasonal ? intervalSeconds : clockState.Substep;
            if (complete)
            {
                if (!(acceptedSeconds > 0f && acceptedSeconds <= intervalSeconds)
                    || (!seasonal && clockState.Steps != 1u))
                {
                    throw new InvalidOperationException("Invalid groundwater transfer interval.");
                }
                if (seasonal && clockState.Substep > 0f && float.IsFinite(clockState.Substep))
                    b.LastSeasonalGroundwaterSubstepSeconds = clockState.Substep;
                return acceptedSeconds;
            }

            dispatches = seasonal
                ? EstimateGroundwaterDispatches(clockState.SecondsLeft, clockState.Substep, maxBatch)
                : 1;
        }
    }
}
