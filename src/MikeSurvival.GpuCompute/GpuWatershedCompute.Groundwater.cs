using System;
using System.Runtime.InteropServices;

namespace MikeSurvival.GpuCompute;

public sealed partial class GpuWatershedCompute
{
    private sealed partial class ResidentSubBasin
    {
        public float LastSeasonalGroundwaterSubstep;
    }

    // One Vulkan worker serializes groundwater trials. The first three
    // words also supply the next DispatchIndirect command.
    private VulkanComputeDevice.GpuBuffer? _groundClock;

    internal int SeasonalFallbackCount { get; private set; }

    private static int EstimateGroundwaterDispatches(float secondsLeft, float substep, int maxBatch)
    {
        const double stagesPerDispatch = 4.0;
        if (maxBatch <= 1 || !(secondsLeft > 0f) || !(substep > 0f))
            return maxBatch;
        double needed = Math.Ceiling((double)secondsLeft / (stagesPerDispatch * (double)substep)) + 1.0;
        if (needed >= maxBatch) return maxBatch;
        if (needed <= 1.0) return 1;
        return (int)needed;
    }

    private static int SeasonalSubstepCount(float intervalSeconds)
    {
        if (intervalSeconds <= 21600.0f)
            return Math.Max(1, (int)Math.Ceiling((double)intervalSeconds / 3600.0));
        return Math.Max(1, (int)Math.Ceiling((double)intervalSeconds / 5400.0));
    }

    // Starts with an open compute list and leaves one open for the
    // weather pass. Drained seasonal intervals run batched Fused_ClipCN
    // substeps with a zero-cost non-negativity guard (explicit dyadic fallback
    // if tripped); live routed intervals run synchronous explicit trials.
    private float RecordGroundwaterPass(ResidentSubBasin b, int src, int dst,
        bool seasonal, float intervalSeconds)
    {
        if (seasonal)
            return RecordSeasonalGroundwaterPass(b, src, dst, intervalSeconds);
        return RecordExplicitGroundwaterPass(b, src, dst, seasonal: false, intervalSeconds);
    }

    private float RecordSeasonalGroundwaterPass(ResidentSubBasin b, int src, int dst, float intervalSeconds)
    {
        VulkanComputeDevice vk = _vk!;
        var clock = _groundClock!;
        int substeps = SeasonalSubstepCount(intervalSeconds);
        float subDt = intervalSeconds / substeps;
        uint dtBits = BitConverter.SingleToUInt32Bits(subDt);
        uint gx = Math.Min(b.InBasinTileCount, 32768u);
        uint gy = (b.InBasinTileCount + 32767u) / 32768u;

        // Seed steps=1 (odd -> stateAt reads dyn_out.s0) and invalid=0 (negFlag).
        ReadOnlySpan<uint> initClock = stackalloc uint[] { 1u, 0u };
        vk.BufferUpdate(clock, 24UL, MemoryMarshal.AsBytes(initClock));

        Span<uint> pc = stackalloc uint[] { 0u, 0u, dtBits, 0u };
        var ds = b.UsVert[src, dst]!;
        for (uint s = 0u; s < (uint)substeps; s++)
        {
            pc[0] = 0u;
            pc[1] = s;
            vk.BindPipeline(_plGwSeasonal[0]!);
            vk.BindDescriptorSet(ds);
            vk.PushConstants(MemoryMarshal.AsBytes(pc));
            vk.Dispatch(gx, gy, 1u);
            vk.ComputeListAddBarrier();

            pc[0] = 1u;
            vk.BindPipeline(_plGwSeasonal[1]!);
            vk.BindDescriptorSet(ds);
            vk.PushConstants(MemoryMarshal.AsBytes(pc));
            vk.Dispatch(gx, gy, 1u);
            vk.ComputeListAddBarrier();
        }

        Span<byte> flagBytes = stackalloc byte[4];
        vk.EndListAndRead(clock, 28UL, flagBytes);
        uint negFlag = BitConverter.ToUInt32(flagBytes);
        vk.ComputeListBegin();
        if (negFlag == 0u)
            return intervalSeconds;

        SeasonalFallbackCount++;
        return RecordExplicitGroundwaterPass(b, src, dst, seasonal: true, intervalSeconds);
    }

    // Starts with an open compute list and leaves one open for the
    // weather pass. Read back the clock only between batches, never
    // the per-column stores. Completed batches dispatch no more tiles.
    private float RecordExplicitGroundwaterPass(ResidentSubBasin b, int src, int dst,
        bool seasonal, float intervalSeconds)
    {
        VulkanComputeDevice vk = _vk!;
        var clock = _groundClock!;
        Span<uint> phase = stackalloc uint[1];
        Span<float> hint = stackalloc float[1];
        Span<byte> state = stackalloc byte[32];
        int maxBatch = seasonal ? 32 : 1;
        float hintSubstep = seasonal ? b.LastSeasonalGroundwaterSubstep : 0f;
        int dispatches = seasonal ? EstimateGroundwaterDispatches(intervalSeconds, hintSubstep, maxBatch) : 1;
        bool first = true;
        while (true)
        {
            if (first)
            {
                hint[0] = hintSubstep;
                vk.BufferUpdate(clock, 20UL, MemoryMarshal.AsBytes(hint));
                vk.BindPipeline(_plVert!);
                vk.BindDescriptorSet(b.UsVert[src, dst]!);
                phase[0] = 0;
                vk.PushConstants(MemoryMarshal.AsBytes(phase));
                vk.Dispatch(1, 1, 1);
                vk.ComputeListAddBarrier();
                first = false;
            }
            else
            {
                vk.BindPipeline(_plVert!);
                vk.BindDescriptorSet(b.UsVert[src, dst]!);
            }
            for (int j = 0; j < dispatches; j++)
            {
                phase[0] = 1;
                vk.PushConstants(MemoryMarshal.AsBytes(phase));
                vk.DispatchIndirect(clock);
                vk.ComputeListAddBarrier(afterIndirect: true);
                phase[0] = 2;
                vk.PushConstants(MemoryMarshal.AsBytes(phase));
                vk.Dispatch(1, 1, 1);
                vk.ComputeListAddBarrier();
            }
            vk.EndListAndRead(clock, 0UL, state);
            if (BitConverter.ToUInt32(state[28..]) != 0)
                throw new InvalidOperationException("Groundwater integration exceeded the clock's representable resolution.");
            float secondsLeft = BitConverter.ToSingle(state[16..]);
            float clockSubstep = BitConverter.ToSingle(state[20..]);
            bool complete = secondsLeft == 0f;
            float accepted = seasonal ? intervalSeconds : clockSubstep;
            if (complete && (!(accepted > 0 && accepted <= intervalSeconds)
                || !seasonal && BitConverter.ToUInt32(state[24..]) != 1))
                throw new InvalidOperationException("Invalid groundwater transfer interval.");
            vk.ComputeListBegin();
            if (complete)
            {
                if (seasonal && clockSubstep > 0f && float.IsFinite(clockSubstep))
                    b.LastSeasonalGroundwaterSubstep = clockSubstep;
                return accepted;
            }
            dispatches = seasonal ? EstimateGroundwaterDispatches(secondsLeft, clockSubstep, maxBatch) : 1;
        }
    }
}
