using System;
using System.Diagnostics;
using System.Threading;

namespace MikeSurvival.GpuCompute;

public sealed partial class GpuStageBCompute
{
    private sealed class BackgroundPacer(VulkanComputeDevice vk,WatershedGpuBudget? budget,Func<bool> pending)
    {
        private int _count,_limit=8;
        private long _start;
        public void Begin() { _count=0; _start=Stopwatch.GetTimestamp(); }
        public bool Limit() => ++_count>_limit;
        public void Done()
        {
            if (_count>1)
            {
                var ms=Stopwatch.GetElapsedTime(_start).TotalMilliseconds;
                double next=(_count-1)*1.8/Math.Max(.05,ms);
                _limit=(int)Math.Clamp(next,1,Math.Min(128,_limit*2));
            }
            Wait();
        }
        public void Wait()
        {
            while (vk.Background)
            {
                if (!pending()) { vk.Background=false; break; }
                budget?.CheckReclamation();
                if (budget==null || budget.AdmitBackground()) break;
                Thread.Sleep(2);
            }
        }
    }
}
