using MikeSurvival.GpuCompute;

namespace MikeSurvival.Model.Tests;

[Collection("VulkanGpu")]
public sealed class GeologicalPublicationTests
{
    [Fact]
    public void TwoSurveyedExits_ShareSoilAndRunoff_AndInternalContactsCannotExport()
    {
        using var terrain=new TerrainField(20260412);
        var stage=terrain.LocalFluvialErosion.StageBCoverage;
        var survey=stage.GetCanonicalSurvey(-18,-41);
        var a=survey.WatershedAt(terrain.VoronoiTerrain,-18,-41);
        var b=survey.WatershedAt(terrain.VoronoiTerrain,-17,-41);
        var west=Assert.Single(a.InteriorL3Cells);
        var east=Assert.Single(b.InteriorL3Cells);
        Assert.Equal((west.Ix+1,west.Iz),east);
        const int w=112,h=96,n=27;
        long x0=west.Ix-1,z0=west.Iz-1;
        int Cell(UnifiedSubBasinDescriptor d) => checked((int)(d.PourPointCellX+n*(d.OriginL3Ix-x0)
            +w*(d.PourPointCellZ+n*(d.OriginL3Iz-z0))));
        var southA=Assert.Single(a.OutletFaces) with { LogicalCell=Cell(a) };
        var southB=Assert.Single(b.OutletFaces) with { LogicalCell=Cell(b) };
        var contact=new UnifiedOutletFace(2*n-1+(n+13)*w,1,0,
            terrain.VoronoiTerrain.SampleElevationAslMeters(WorldGrid.CoordMinMeters(WorldGridLevel.L3,east.Ix)+Meter.Create(1),
                WorldGrid.CoordMinMeters(WorldGridLevel.L3,east.Iz)+Meter.Create(27)),WorldGrid.L0Meters);
        var area=WorldGrid.L3AreaM2*Fraction.Of(2);
        UnifiedSubBasinDescriptor Domain(params UnifiedOutletFace[] faces) => new(a.Id,
            WorldGrid.CoordMinMeters(WorldGridLevel.L3,x0),WorldGrid.CoordMinMeters(WorldGridLevel.L3,z0),
            w,h,WorldGrid.L0Meters,area,area,2*n*n,Cell(a)%w,Cell(a)/w,a.MinElevAslMeters,a.MaxElevAslMeters,
            a.PourPointElevAslMeters,west.Ix,east.Ix,west.Iz,east.Iz,x0,z0,[west,east],west.Ix,west.Iz,
            a.TotalBankfullRunoffM3PerSec+b.TotalBankfullRunoffM3PerSec,outletFaces:faces);
        Assert.Throws<ArgumentException>(()=>Domain(southA,southA with { StepX=1,StepZ=0 }));
        using var gpu=new GpuStageBCompute();
        StageBSubBasinOutput Solve(UnifiedSubBasinDescriptor d) =>
            gpu.SolveSubBasin(new StageBSubBasinInput(d,terrain.VoronoiTerrain,terrain.Geology,terrain.ValleyDatumAslMeters));
        Assert.Throws<ArgumentException>(()=>Solve(Domain(contact)));
        var one=Solve(a);
        var two=Solve(b);
        var combined=Solve(Domain(southB,contact,southA));
        var replay=Solve(Domain(southA,southB));
        Assert.Equal(combined.BankfullDischargeM3PerSec,replay.BankfullDischargeM3PerSec);
        Assert.Equal(combined.SurfaceElevLocalMeters,replay.SurfaceElevLocalMeters);
        Assert.Equal(2,combined.OutletResults.Count);
        Assert.DoesNotContain(combined.OutletResults,x=>x.Face==contact);
        var split=Assert.Single(combined.OutletResults,x=>x.Face==southA);
        var through=combined.BankfullDischargeM3PerSec[Cell(a)];
        Assert.True(split.FinalOutflowM3PerSec>DischargeM3PerSec.Zero && split.FinalOutflowM3PerSec<through);
        Assert.True(through<combined.PourPointBankfullOutflow);
        double q=combined.OutletResults.Sum(c=>c.FinalOutflowM3PerSec.CubicMetersPerSec().ToDisplayDouble());
        double total=combined.PourPointBankfullOutflow.CubicMetersPerSec().ToDisplayDouble();
        Assert.InRange(Math.Abs(q-total),0,total*1e-6);

        Meter Height(StageBSubBasinOutput data,long page,int x,int z) => data.SurfaceElevLocalMeters[
            (int)((west.Iz-data.Basin.OriginL3Iz)*n+z)*data.GridWidth+(int)((page-data.Basin.OriginL3Ix)*n+x)];
        double MedianJump(StageBSubBasinOutput left,StageBSubBasinOutput right) =>
            Enumerable.Range(0,n).Select(z=>Math.Abs((Height(left,west.Ix,n-1,z)-Height(right,east.Ix,0,z))
                .Meters().ToDisplayDouble())).Order().ElementAt(n/2);
        // Both halves are low-energy hillslopes. Exchange smooths the artificial
        // stock discontinuity without exporting sediment through the controls.
        Assert.True(MedianJump(combined,combined)<MedianJump(one,two)/2);
        Assert.All(combined.SedimentExportVolumesM3,v=>Assert.Equal(VolumeM3.Zero,v));
        Assert.Throws<ArgumentException>(()=>stage.GetWatershedSurface(combined.Basin));
    }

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
