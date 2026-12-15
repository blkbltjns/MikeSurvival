using System;
using System.Runtime.InteropServices;

namespace MikeSurvival.GpuCompute;

public sealed partial class GpuWatershedCompute
{
    // One Vulkan worker serializes groundwater trials. The first three
    // words also supply the next DispatchIndirect command.
    private VulkanComputeDevice.GpuBuffer? _groundClock;

    // Starts with an open compute list and leaves one open for the
    // weather pass. Read back the clock only between batches, never
    // the per-column stores. Completed batches dispatch no more tiles.
    private float RecordGroundwaterPass(ResidentSubBasin b, int src, int dst,
        bool seasonal, float intervalSeconds)
    {
        VulkanComputeDevice vk = _vk!;
        var clock = _groundClock!;
        Span<uint> phase = stackalloc uint[1];
        Span<byte> state = stackalloc byte[32];
        // Bound work per submission as coverage grows. Only the GPU clock
        // chooses how many physical steps the interval actually needs.
        int batch = seasonal ? Math.Min(32, Math.Max(1, 128_000_000 / b.CellCount)) : 1;
        bool first = true;
        while (true)
        {
            vk.BindPipeline(_plVert!);
            vk.BindDescriptorSet(b.UsVert[src, dst]!);
            if (first)
            {
                phase[0] = 0;
                vk.PushConstants(MemoryMarshal.AsBytes(phase));
                vk.Dispatch(1, 1, 1);
                vk.ComputeListAddBarrier();
                first = false;
            }
            for (int j = 0; j < batch; j++)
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
            vk.ComputeListEnd();
            vk.SubmitAndSync();
            vk.BufferGetData(clock, 0UL, state);
            if (BitConverter.ToUInt32(state[28..]) != 0)
                throw new InvalidOperationException("Groundwater integration exceeded the clock's representable resolution.");
            bool complete = BitConverter.ToSingle(state[16..]) == 0;
            float accepted = seasonal ? intervalSeconds : BitConverter.ToSingle(state[20..]);
            if (complete && (!(accepted > 0 && accepted <= intervalSeconds)
                || !seasonal && BitConverter.ToUInt32(state[24..]) != 1))
                throw new InvalidOperationException("Invalid groundwater transfer interval.");
            vk.ComputeListBegin();
            if (complete) return accepted;
        }
    }
}
