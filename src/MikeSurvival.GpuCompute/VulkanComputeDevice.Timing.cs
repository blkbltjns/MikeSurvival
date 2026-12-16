using System;
using System.Diagnostics;
using Silk.NET.Vulkan;

namespace MikeSurvival.GpuCompute;

internal sealed unsafe partial class VulkanComputeDevice
{
    private readonly WatershedGpuBudget? _budget;
    internal bool Background { get; set; }
    private QueryPool _timer;
    private uint _timestampBits;
    private double _timestampPeriod;
    private long _submissionStart;

    private void CreateTimer()
    {
        if (_budget==null || _timestampBits==0) return;
        var info=new QueryPoolCreateInfo
        {
            SType=StructureType.QueryPoolCreateInfo, QueryType=QueryType.Timestamp, QueryCount=2
        };
        CheckVk(_vk.CreateQueryPool(_device,in info,null,out _timer),"vkCreateQueryPool");
    }

    private void StartTimer()
    {
        if (_timer.Handle==0) return;
        _vk.CmdResetQueryPool(_cmdBuf,_timer,0,2);
        _vk.CmdWriteTimestamp(_cmdBuf,PipelineStageFlags.TopOfPipeBit,_timer,0);
    }

    private void EndTimer()
    {
        if (_timer.Handle!=0) _vk.CmdWriteTimestamp(_cmdBuf,PipelineStageFlags.BottomOfPipeBit,_timer,1);
    }

    // The regular fence already completed. No extra queue submission or GPU wait.
    private void ChargeTimer()
    {
        if (_budget==null) return;
        if (_timer.Handle==0)
        {
            _budget.ChargeTime(Stopwatch.GetTimestamp()-_submissionStart,Background,true);
            return;
        }
        ulong* t=stackalloc ulong[2];
        CheckVk(_vk.GetQueryPoolResults(_device,_timer,0,2,2*sizeof(ulong),t,sizeof(ulong),
            QueryResultFlags.Result64Bit),"vkGetQueryPoolResults");
        ulong mask=ulong.MaxValue>>(64-(int)_timestampBits);
        ulong ticks=unchecked(t[1]-t[0])&mask;
        long elapsed=(long)Math.Ceiling(ticks*_timestampPeriod*(Stopwatch.Frequency/1e9));
        _budget.ChargeTime(elapsed,Background,false);
    }
}
