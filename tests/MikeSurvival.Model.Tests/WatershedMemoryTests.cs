using MikeSurvival.GpuCompute;

namespace MikeSurvival.Model.Tests;

[Collection("VulkanGpu")]
public sealed class WatershedMemoryTests
{
    [Fact]
    public async Task AnnouncedLiveSwitch_ReclaimsAPacedSpeculativeWorkspace()
    {
        var budget=new WatershedGpuBudget();
        using var active=new VulkanComputeDevice(budget);
        using var gpu=new GpuStageBCompute(budget);
        using var terrain=new TerrainField(20260412);
        var stage=terrain.LocalFluvialErosion.StageBCoverage;
        var survey=stage.GetCanonicalSurvey(-18,-41);
        var descriptor=survey.WatershedAt(terrain.VoronoiTerrain,-12,-41);
        Assert.Equal(50_301,descriptor.InBasinCellCount);
        var before=budget.Memory;
        var input=new StageBSubBasinInput(descriptor,terrain.VoronoiTerrain,terrain.Geology,terrain.ValleyDatumAslMeters)
            { PublishPages=true, MapPublishedFields=true, BackgroundPending=()=>true };
        var speculative=Task.Run(()=>gpu.SolveSubBasin(input));
        Assert.True(SpinWait.SpinUntil(()=>budget.Time.TotalBackgroundMs>0,TimeSpan.FromSeconds(10)));
        Assert.True(budget.Memory.LocalBytes>before.LocalBytes);
        budget.BeginLiveRequest();
        try
        {
            // Announce demand that conflicts with the running workspace,
            // without actually forcing our Vulkan driver into genuine OOM.
            using (active.PlanLoad((ulong)before.HeapBytes))
            {
                await Assert.ThrowsAsync<StageBDeferredException>(()=>speculative);
                Assert.Equal(before.LocalBytes,budget.Memory.LocalBytes);
                Assert.Equal(0,budget.Memory.PendingBytes);
                var live=active.CreateStorageBuffer(1UL<<20);
                active.FreeBuffer(live);
            }
        }
        finally { budget.EndLiveRequest(); }
        Assert.Equal(0,budget.Memory.PlannedBytes);
        Assert.Equal(1,budget.Memory.Deferrals);
        Assert.Equal(before.LocalBytes,budget.Memory.LocalBytes);
    }

    [Fact]
    public void SharedBudget_PreservesForegroundDataAndRetriesBackgroundAfterPressure()
    {
        var budget = new WatershedGpuBudget();
        using (var active = new VulkanComputeDevice(budget))
        using (var background = new VulkanComputeDevice(budget) { Background = true })
        {
            var start = budget.Memory;
            Assert.True(start.HeapBytes > 0);
            long committed = start.LocalBytes;
            byte[] payload = BitConverter.GetBytes(0x1234abcd);
            var live = active.CreateStorageBuffer(3UL << 20, payload);
            var host = active.CreateStorageBuffer(2UL << 20, preferHost:true);
            committed += (long)(live.LocalBytes + host.LocalBytes);
            Assert.Equal(committed, budget.Memory.LocalBytes);

            if (active.SupportsResidency)
            {
                var slots = active.Reserve(64UL << 20);
                Assert.Equal(committed, budget.Memory.LocalBytes);
                active.Commit(slots, 0, 4096);
                active.Commit(slots, 0, 4096);
                active.Commit(slots, 63UL << 20, 4096);
                Assert.InRange(slots.AllocatedBytes, 8192UL, slots.SizeBytes);
                Assert.Equal(committed + (long)slots.LocalBytes, budget.Memory.LocalBytes);
                active.FreeBuffer(slots);
                Assert.Equal(committed, budget.Memory.LocalBytes);
            }

            // An announced load consumes admission headroom without forcing
            // a destructive out-of-memory condition on the test machine.
            using (active.PlanLoad((ulong)start.HeapBytes))
            {
                Assert.Throws<StageBDeferredException>(() => background.CreateStorageBuffer(1UL << 20));
                Assert.Equal(committed, budget.Memory.LocalBytes);
                Assert.Equal(0, budget.Memory.PendingBytes);
                Assert.Equal(payload, active.BufferGetData(live, 0, 4));
            }
            Assert.Equal(0, budget.Memory.PlannedBytes);
            var job = background.CreateStorageBuffer(1UL << 20, payload);
            Assert.Equal(committed + (long)job.LocalBytes, budget.Memory.LocalBytes);
            Assert.Equal(payload, background.BufferGetData(job, 0, 4));
            background.FreeBuffer(job);
            background.FreeBuffer(job);
            Assert.Equal(committed, budget.Memory.LocalBytes);
        }
        Assert.Equal(0, budget.Memory.LocalBytes);
        Assert.Equal(0, budget.Memory.PendingBytes);
        Assert.Equal(1, budget.Memory.Deferrals);
    }
}
