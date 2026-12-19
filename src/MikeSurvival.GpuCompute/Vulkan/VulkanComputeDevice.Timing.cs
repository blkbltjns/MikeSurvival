using System;
using System.Diagnostics;
using Silk.NET.Vulkan;

namespace MikeSurvival.GpuCompute;

internal sealed unsafe partial class VulkanComputeDevice
{
    private const double NanosecondsPerSecond = 1_000_000_000.0;

    private readonly WatershedGpuBudget? _budget;
    internal bool Background { get; set; }

    private QueryPool _timer;
    private uint _timestampValidBits;
    private double _timestampPeriodNs;
    private long _submissionStartTicks;

    private void CreateTimer()
    {
        if (_budget is null
            || _timestampValidBits == 0u
            || _timestampValidBits > 64u
            || !(_timestampPeriodNs > 0.0)
            || !double.IsFinite(_timestampPeriodNs))
        {
            return;
        }

        var info = new QueryPoolCreateInfo
        {
            SType = StructureType.QueryPoolCreateInfo,
            QueryType = QueryType.Timestamp,
            QueryCount = 2u,
        };
        CheckVk(_vk.CreateQueryPool(_device, in info, null, out _timer), "create GPU timestamp query pool");
    }

    private void StartTimer()
    {
        if (_timer.Handle == 0UL)
            return;
        _vk.CmdResetQueryPool(_cmdBuf, _timer, 0u, 2u);
        _vk.CmdWriteTimestamp(_cmdBuf, PipelineStageFlags.TopOfPipeBit, _timer, 0u);
    }

    private void EndTimer()
    {
        if (_timer.Handle != 0UL)
            _vk.CmdWriteTimestamp(_cmdBuf, PipelineStageFlags.BottomOfPipeBit, _timer, 1u);
    }

    // The submission fence already signaled; read GPU timestamps without another queue wait.
    private void RecordElapsedGpuTime()
    {
        if (_budget is null)
            return;

        if (_timer.Handle == 0UL)
        {
            long wallTicks = Math.Max(0L, Stopwatch.GetTimestamp() - _submissionStartTicks);
            _budget.ChargeTime(wallTicks, Background, estimated: true);
            return;
        }

        ulong* timestamps = stackalloc ulong[2];
        CheckVk(
            _vk.GetQueryPoolResults(
                _device,
                _timer,
                0u,
                2u,
                (nuint)(2 * sizeof(ulong)),
                timestamps,
                sizeof(ulong),
                QueryResultFlags.Result64Bit | QueryResultFlags.ResultWaitBit),
            "read GPU timestamp query results");

        ulong wrapMask = _timestampValidBits >= 64u
            ? ulong.MaxValue
            : (1UL << (int)_timestampValidBits) - 1UL;
        ulong rawDeltaTicks = unchecked(timestamps[1] - timestamps[0]) & wrapMask;
        double scaledStopwatchTicks = rawDeltaTicks * _timestampPeriodNs * (Stopwatch.Frequency / NanosecondsPerSecond);
        if (!double.IsFinite(scaledStopwatchTicks) || scaledStopwatchTicks < 0.0)
        {
            long fallbackTicks = Math.Max(0L, Stopwatch.GetTimestamp() - _submissionStartTicks);
            _budget.ChargeTime(fallbackTicks, Background, estimated: true);
            return;
        }

        long elapsedTicks = (long)Math.Min(Math.Ceiling(scaledStopwatchTicks), (double)long.MaxValue);
        _budget.ChargeTime(elapsedTicks, Background, estimated: false);
    }
}
