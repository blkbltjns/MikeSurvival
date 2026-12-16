using MikeSurvival.GpuCompute;

namespace MikeSurvival.Model.Tests;

[Collection("VulkanGpu")]
public sealed class TerrainNeighborhoodTests
{
    [Fact]
    public void BusyCenterAndAllNeighbors_ShareServiceAndKeepProgressOnMovement()
    {
        var schedule=new StageBCoverageManager.SectorSchedule();
        schedule.Move(0,0);
        var service=new long[9];
        var last=new long[9];
        long elapsed=0;
        for (int turn=0;turn<50_000;++turn)
        {
            // A permanently backlogged center and all eight neighbors. Keep
            // the focus near one corner, with markedly different job costs.
            var next=schedule.Next(39,39,_=>true)!;
            int index=(int)(3*(next.Z+1)+next.X+1);
            long cost=((turn*7+index*3)%11) switch { 0=>8430,3=>315,6=>299,8=>830,_=>478 };
            Assert.InRange(elapsed-last[index],0,24*8430L);
            next.Charge(cost);
            elapsed+=cost;
            service[index]+=cost;
            last[index]=elapsed;
        }
        Assert.InRange(service[4]/(double)elapsed,.495,.505);
        for(int i=0;i<9;i++) if(i!=4) Assert.InRange(service[i]/(double)elapsed,.061,.064);

        var retained=schedule.Slots.Where(s=>s.X<=0).ToArray();
        schedule.Move(-1,0);
        Assert.Equal(9,schedule.Slots.Count);
        Assert.Equal(6,retained.Length);
        Assert.All(retained,s=>Assert.Contains(s,schedule.Slots));
        Assert.All(schedule.Slots,s=>Assert.True(s.Service>0));
        schedule.Move(0,0);
        Assert.All(retained,s=>Assert.Contains(s,schedule.Slots));
    }

    [Fact]
    public async Task GrowingNeighborhood_ReusesOnePhysicalSolveForForegroundAndBackground()
    {
        var clock=new WatershedGpuBudget();
        using var gpu=new GpuStageBCompute(clock);
        using var terrain=new TerrainField(20260412);
        var stage=terrain.LocalFluvialErosion.StageBCoverage;
        stage.AttachGpuCompute(gpu);
        var survey=stage.GetCanonicalSurvey(-18,-41);
        var first=stage.GetOrSolveL3Container(-18,-41);
        var issued=new System.Collections.Concurrent.ConcurrentQueue<UnifiedSubBasinId>();
        stage.SubBasinCommitted+=d=>issued.Enqueue(d.Id);
        stage.QueueNeighborhoodCoverage(Meter.Create(-18*54),Meter.Create(-41*54));
        try
        {
            Assert.True(SpinWait.SpinUntil(()=>stage.CurrentTerrainJob.IsValid &&
                clock.Time.TotalBackgroundMs>0,TimeSpan.FromSeconds(10)));
            var key=stage.CurrentTerrainJob;
            Assert.True(survey.TryGetSubBasin(key,out var target));
            Assert.InRange(target!.InteriorL3Cells.Length,1,100);
            var x=target.PourPointL3Ix;
            var z=target.PourPointL3Iz;
            for (int i=0; i<100; ++i)
                stage.QueueNeighborhoodCoverage(Meter.Create(-18*54+i%7),Meter.Create(-41*54+i%7));
            stage.QueueNeighborhoodCoverage(Meter.Create(x*54),Meter.Create(z*54));
            var requests=Enumerable.Range(0,8).Select(_=>Task.Run(()=>stage.GetOrSolveL3Container(x,z))).ToArray();
            var replies=await Task.WhenAll(requests);
            Assert.All(replies,r=>Assert.Equal(key,r.SourceBasinId));
            Assert.True(SpinWait.SpinUntil(()=>issued.Contains(key),TimeSpan.FromSeconds(2)));
            Assert.Equal(1,issued.Count(id=>id==key));
            Assert.Equal(0,stage.InterruptedBackgroundSolves);
            Assert.True(stage.IsSubBasinSolved(first.SourceBasinId));
            Assert.True(clock.Time.TotalActiveMs>0);
        }
        finally
        {
            stage.DrainAndCancelBackgroundQueue();
        }
        stage.ThrowIfBackgroundFaulted();
        Assert.False(stage.IsBackgroundWorkerRunning);
    }
}
