using MikeSurvival.GpuCompute;

namespace MikeSurvival.Model.Tests;

[Collection("VulkanGpu")]
public sealed class GeologicalPublicationTests
{
    [Fact]
    [Trait("Category", "LongRunning")]
    public void LastCoreExit_PublishesOnlyItsCoreAndRetainsTheOutsideContributor()
    {
        using var terrain=new TerrainField(20260412);
        var stage=terrain.LocalFluvialErosion.StageBCoverage;
        var partition=stage.GetCanonicalSurvey(0,0);
        var large=partition.WatershedAt(terrain.VoronoiTerrain,0,0);
        Assert.Equal((-40L,-38L),(large.PourPointL3Ix,large.PourPointL3Iz));
        Assert.Equal(8_831_106L,large.InBasinCellCount);
        Assert.Equal((-1,0),(large.OutletStepX,large.OutletStepZ));
        // This smaller physical exit in L7 (0, 1) has 23 core pages plus one external contributor (4, 40).
        var southSector=stage.GetCanonicalSurvey(6,41);
        var basin=southSector.WatershedAt(terrain.VoronoiTerrain,6,41);
        Assert.Equal(24,basin.InteriorL3Cells.Length);
        Assert.Equal((0,-1),(basin.OutletStepX,basin.OutletStepZ));
        var contributor=Assert.Single(basin.InteriorL3Cells,p=>!StageBCoverageManager.OwnsPublicPage(basin,p.Ix,p.Iz));
        Assert.Equal((4L,40L),contributor);
        Assert.Equal((6L,41L),southSector.Exterior(contributor.Ix,contributor.Iz));
        Assert.False(southSector.TryGetOutlet(6,40,out _));
        Assert.Throws<ArgumentException>(()=>stage.GetWatershedSurface(
            partition.WatershedAtOutlet(terrain.VoronoiTerrain,-16,25)));
        Assert.Throws<ArgumentException>(()=>stage.GetWatershedSurface(basin.ForPublicationIn(0,1)));
        Assert.Equal(0,stage.CachedSubBasinCount);

        foreach (var domain in new[] { basin,large })
        {
            // Measure the lowest paired sill along the actual exit face using
            // the immediately adjacent 2 m receiver across the edge.
            int sx=domain.OutletStepX, sz=domain.OutletStepZ;
            Meter x0=WorldGrid.CoordMinMeters(WorldGridLevel.L3,domain.PourPointL3Ix);
            Meter z0=WorldGrid.CoordMinMeters(WorldGridLevel.L3,domain.PourPointL3Iz);
            var control=Enumerable.Range(0,27).Select(k=>
            {
                int lx=sx==0 ? k : (sx<0 ? 0 : 26);
                int lz=sz==0 ? k : (sz<0 ? 0 : 26);
                var x=x0+Meter.Create(2*lx+1);
                var z=z0+Meter.Create(2*lz+1);
                var a=terrain.VoronoiTerrain.SampleElevationAslMeters(x,z);
                var b=terrain.VoronoiTerrain.SampleElevationAslMeters(
                    x+WorldGrid.L0Meters*Fraction.Of(sx),z+WorldGrid.L0Meters*Fraction.Of(sz));
                return (x,z,a,b);
            }).OrderBy(p=>Meter.Max(p.a,p.b).Meters().ToDisplayDouble()).First();
            Assert.Equal(control.x,domain.CellCenterWorldXMeters(domain.PourPointCellX));
            Assert.Equal(control.z,domain.CellCenterWorldZMeters(domain.PourPointCellZ));
            Assert.Equal(control.a,domain.PourPointElevAslMeters);
            Assert.Equal(control.b,domain.OutletControlAslMeters);
            Assert.Equal(WorldGrid.L0Meters,domain.OutletControlDistanceMeters);
        }
        using var gpu=new GpuStageBCompute();
        terrain.AttachStageBCompute(gpu);
        int commits=0;
        stage.SubBasinCommitted+=_=>Interlocked.Increment(ref commits);
        var status=terrain.EnsureStageBActiveSubBasinAround(
            basin.CellCenterWorldXMeters(basin.PourPointCellX),basin.CellCenterWorldZMeters(basin.PourPointCellZ));
        Assert.True(status.IsActiveWatershedSolved);
        Assert.Equal(southSector.SubBasins.Count,status.TotalL7Count);
        Assert.Equal(1,status.SolvedL7Count);
        var solution=stage.GetWatershedSurface(basin);
        var expected=DischargeM3PerSec.FromRunoff(StageBPhysicsConstants.FormativeRunoffRateMps,
            AreaM2.SquareMeters(24*54*54)).CubicMetersPerSec().ToDisplayDouble();
        Assert.InRange(Math.Abs(gpu.LastGeologicOutflowM3PerSec.CubicMetersPerSec().ToDisplayDouble()-expected),0,expected*1e-5);
        Assert.Equal(23,stage.CachedL3ContainerCount);
        Assert.False(stage.TryGetL3Container(contributor.Ix,contributor.Iz,out _));
        Assert.False(stage.TryGetL3Container(6,40,out _));
        Assert.True(stage.TryGetL3Container(6,41,out var core));
        Assert.Equal(basin.Id,core!.SourceBasinId);
        Assert.Throws<ArgumentException>(()=>solution.ReadPage!(6,41,large.Id));
        var external=solution.ReadPage!(contributor.Ix,contributor.Iz,basin.Id);
        GC.Collect();
        Assert.True(stage.TryGetSolvedSubBasin(basin.Id,out var dense));
        Assert.Equal(basin.InBasinCellCount,dense!.InBasinMask.LongCount(v=>v));
        Assert.Equal(solution.SedimentExportVolumesM3,dense.SedimentExportVolumesM3);
        var route=UnifiedWatershedPartition.BuildRoutingGrid(terrain,basin);
        int start=Array.IndexOf(basin.InteriorL3Cells,contributor)*729;
        Assert.Equal(external.SurfaceElevLocalMeters[0]+terrain.ValleyDatumAslMeters,route.GetCell(start).ElevAslMeters);
        var rectangle=UnifiedWatershedPartition.BuildStatic2mBasinGrid(terrain,basin);
        Assert.Equal(route.GetCell(start),rectangle.GetCell(route.Logical(start)));
        Assert.Equal(1,commits);
        Assert.Equal(1,stage.CachedSubBasinCount);
        Assert.False(stage.TryGetL3Container(contributor.Ix,contributor.Iz,out _));
    }

    [Fact]
    public void WholeSurveyEviction_KeepsOutstandingReaderAndRebuildsExactCore()
    {
        using var terrain=new TerrainField(20260412);
        using var gpu=new GpuStageBCompute();
        using var stage=new StageBCoverageManager(terrain.VoronoiTerrain,terrain.Geology,
            terrain.ValleyDatumAslMeters,maxCachedSubBasins:1);
        stage.AttachGpuCompute(gpu);
        var survey=stage.GetCanonicalSurvey(0,-81);
        var a=survey.WatershedAt(terrain.VoronoiTerrain,-18,-41);
        var b=survey.WatershedAt(terrain.VoronoiTerrain,33,-41);
        Assert.Single(a.InteriorL3Cells);
        Assert.Single(b.InteriorL3Cells);
        var outstanding=stage.GetWatershedSurface(a);
        stage.GetWatershedSurface(b);
        Assert.False(stage.IsSubBasinSolved(a.Id));
        Assert.False(stage.TryGetL3Container(-18,-41,out _));
        Assert.True(stage.TryGetL3Container(33,-41,out _));
        GC.Collect();
        var retained=outstanding.ReadPage!(-18,-41,a.Id);
        var replay=stage.GetWatershedSurface(a);
        Assert.NotSame(outstanding,replay);
        Assert.True(stage.TryGetL3Container(-18,-41,out var rebuilt));
        Assert.Equal(retained.SurfaceElevLocalMeters,rebuilt!.SurfaceElevLocalMeters);
        Assert.Equal(retained.RegolithDepthMeters,rebuilt.RegolithDepthMeters);
        Assert.Equal(retained.BankfullDischargeM3PerSec,rebuilt.BankfullDischargeM3PerSec);
        Assert.Equal(outstanding.SedimentExportVolumesM3,replay.SedimentExportVolumesM3);
        Assert.False(stage.IsSubBasinSolved(b.Id));
        Assert.Equal(1,stage.CachedL3ContainerCount);
    }

    [Fact]
    [Trait("Category", "LongRunning")]
    public void GeologicalPublication_ConcurrentReadersRetainExactTerrainAfterSolverDisposal()
    {
        using var terrain=new TerrainField(20260412);
        var partition=terrain.LocalFluvialErosion.StageBCoverage.GetL7SubBasins(
            Meter.Zero,Meter.Zero,out _,out _);
        var survey=partition.WatershedAtOutlet(terrain.VoronoiTerrain,-16,25);
        StageBSubBasinOutput Solve(bool map)
        {
            using var gpu=new GpuStageBCompute { ExerciseMappedGeology=map };
            var (output,command)=Submit(gpu);
            // A published solve must permit collection of the completed
            // command's private input while the worker and pages remain live.
            GC.Collect();
            Assert.False(command.IsAlive);
            GC.KeepAlive(gpu);
            return output;
        }

        [System.Runtime.CompilerServices.MethodImpl(System.Runtime.CompilerServices.MethodImplOptions.NoInlining)]
        (StageBSubBasinOutput,WeakReference) Submit(GpuStageBCompute gpu)
        {
            var input=new StageBSubBasinInput(survey,terrain.VoronoiTerrain,terrain.Geology,
                terrain.ValleyDatumAslMeters) { PublishPages=true };
            return (gpu.SolveSubBasin(input),new WeakReference(input));
        }
        var managed=Solve(false);
        var mapped=Solve(true);
        Assert.Equal(managed.SedimentExportVolumesM3,mapped.SedimentExportVolumesM3);
        Assert.Equal(managed.SedimentExportSizesMeters,mapped.SedimentExportSizesMeters);
        Assert.True(mapped.PourPointBankfullOutflow>DischargeM3PerSec.Zero);
        Assert.Throws<InvalidOperationException>(()=>mapped.ReadPage!(
            survey.OriginL3Ix-1,survey.OriginL3Iz,survey.Id));

        int n=survey.InteriorL3Cells.Length;
        Assert.True(n>1);
        Parallel.For(0,n*2,i=>
        {
            var (x,z)=survey.InteriorL3Cells[i<n ? i : 2*n-i-1];
            var a=managed.ReadPage!(x,z,survey.Id);
            var b=mapped.ReadPage!(x,z,survey.Id);
            Assert.Equal(a.SurfaceElevLocalMeters,b.SurfaceElevLocalMeters);
            Assert.Equal(a.RegolithDepthMeters,b.RegolithDepthMeters);
            Assert.Equal(a.GrainD50Meters,b.GrainD50Meters);
            Assert.Equal(a.BedrockErodFactor,b.BedrockErodFactor);
            Assert.Equal(a.FractureWeakness,b.FractureWeakness);
            Assert.Equal(a.BankfullDischargeM3PerSec,b.BankfullDischargeM3PerSec);
            Assert.Equal(a.BedCarveMeters,b.BedCarveMeters);
            Assert.Equal(a.Rocks.Select(r=>r.Block.Id),b.Rocks.Select(r=>r.Block.Id));
            Assert.Equal(a.Columns.Patches.Count,b.Columns.Patches.Count);
            foreach (var (cell,left) in a.Columns.Patches)
            {
                var right=b.Columns.Patches[cell];
                Assert.Equal(left.Side,right.Side);
                for (int j=0;j<left.Side*left.Side;++j) Assert.Equal(left[j],right[j]);
            }
        });
    }
}
