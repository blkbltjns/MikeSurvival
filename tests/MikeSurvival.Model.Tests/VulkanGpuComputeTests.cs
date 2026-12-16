using System;
using System.Collections.Generic;
using System.IO;
using MikeSurvival.GpuCompute;
using Xunit.Abstractions;

namespace MikeSurvival.Model.Tests;

[CollectionDefinition("VulkanGpu", DisableParallelization = true)]
public sealed class VulkanGpuCollectionDefinition
{
}

[Collection("VulkanGpu")]
public sealed class VulkanGpuComputeTests
{
    private readonly ITestOutputHelper _output;

    public VulkanGpuComputeTests(ITestOutputHelper output)
    {
        _output = output;
    }

    [Fact]
    [Trait("Category", "LongRunning")]
    public void StageB_RealVulkanGpu_MeetsBedClosureSeamAndPerformanceInvariants()
    {
        using var terrain = new TerrainField(20260412);
        UnifiedWatershedPartitionResult partition = UnifiedWatershedPartition.PartitionAroundSpawn(terrain);
        GpuStageBCompute gpuStageB = TestTerrainCache.GetSharedGpuStageB();

        // This 4.943 square kilometre headwater has about 1.24 million
        // active cells. Test resource limits with this fixed workload.
        var contributingArea = partition.WatershedAtOutlet(terrain.VoronoiTerrain,-6,30);
        Assert.Equal(1_235_655L,contributingArea.InBasinCellCount);
        GpuStageBCompute.StageBInvariantResult res = gpuStageB.VerifyGpuPhysicalInvariants(terrain, contributingArea);
        _output.WriteLine(res.Summary);

        Assert.True(res.Passed, $"Stage B real Vulkan GPU invariants failed:\n{res.Summary}");
        Assert.InRange(res.MaxBedErrorMeters, 0, 1e-6);
        Assert.InRange(res.MaxFluvialUndershootMeters, 0, 0.001);
        Assert.InRange(res.MaxPitBeforeWeatheringMeters, 0, 0.001);
        Assert.True(res.MaxL3SeamErrorMeters < 1e-4,
            $"Expected L3 seam error < 1e-4 m, got {res.MaxL3SeamErrorMeters:E3} m.");
        Assert.True(res.PourPointQ > 0.0,
            $"Expected positive pour-point discharge, got {res.PourPointQ:F4} m^3/s.");
        Assert.True(res.MaxIncisionMeters > 0.3,
            $"Expected meaningful channel incision > 0.3 m, got {res.MaxIncisionMeters:F3} m.");
    }

    [Fact]
    [Trait("Category", "LongRunning")]
    public void WholeWatershed_35SquareKilometers_ConservesRunoffBedAndSharedEdges()
    {
        using var terrain = new TerrainField(20260412);
        var partition = UnifiedWatershedPartition.PartitionAroundSpawn(terrain);
        var domain = partition.WatershedAt(terrain.VoronoiTerrain,0,0);
        Assert.Equal(8_831_106L,domain.InBasinCellCount);
        var gpu = TestTerrainCache.GetSharedGpuStageB();
        var result = gpu.VerifyGpuPhysicalInvariants(terrain,domain);
        _output.WriteLine(result.Summary);
        Assert.True(result.PhysicalInvariantsPassed,result.Summary);
        double expected = DischargeM3PerSec.FromRunoff(StageBPhysicsConstants.FormativeRunoffRateMps,
            domain.DrainageAreaM2).CubicMetersPerSec().ToDisplayDouble();
        Assert.InRange(Math.Abs(result.PourPointQ-expected),0,expected*1e-5);
        Assert.InRange(Math.Abs(gpu.LastGeologicOutflowM3PerSec.CubicMetersPerSec().ToDisplayDouble()-expected),
            0,expected*1e-5);
    }

    [Fact]
    [Trait("Category", "LongRunning")]
    public void Watershed2m_SpawnCreekBend_DrainsObservedPoolAcrossACellFace()
    {
        using TerrainField terrain = TestTerrainCache.CreateWithCachedStageB(20260412);
        var basin = terrain.LocalFluvialErosion.StageBCoverage.GetOrSolveBasinAt(Meter.Create(388), Meter.Create(256));
        int At(int x, int z)
        {
            Assert.True(basin.Basin.TryWorldToCell(Meter.Create(x), Meter.Create(z), out int i, out int j));
            return j * basin.GridWidth + i;
        }
        int upstream = At(388, 256), downstream = At(390, 258);
        int east = At(390, 256), south = At(388, 258);
        Meter saddle = Meter.Min(basin.SurfaceElevLocalMeters[east], basin.SurfaceElevLocalMeters[south]);
        // The 07:47 live watershed held a 40 cm pool here. This is a transient
        // storage test on the solved geological bed.
        Meter upstreamStage = basin.SurfaceElevLocalMeters[upstream] + Meter.Create(0.40);
        Assert.True(basin.SurfaceElevLocalMeters[downstream] < upstreamStage);
        Assert.True(saddle < upstreamStage,
            $"The face-flux solver cannot drain the observed pool around this bend. Saddle {saddle}, stage {upstreamStage}, " +
            $"bedrock {basin.BedrockElevLocalMeters[east]}, {basin.BedrockElevLocalMeters[south]}.");
    }

    [Fact]
    public void Watershed2m_SectionIntegratesCountercurrentsAndStopsAtAnIsland()
    {
        const int n = 32;
        var area = AreaM2.SquareMeters(n*n*4);
        var descriptor = new UnifiedSubBasinDescriptor(
            UnifiedSubBasinId.FromPourPoint(1,1),
            Meter.Create(-21),Meter.Create(-21),n,n,WorldGrid.L0Meters,area,area,
            n*n,30,30,Meter.Create(2846),Meter.Create(2850),Meter.Create(2850));
        var cells = new UnifiedCell2mStatic[n*n];
        Array.Fill(cells,new UnifiedCell2mStatic(Meter.Create(2850), Meter.Zero, Fraction.Zero,
            Fraction.One,Fraction.Zero,Fraction.Zero,Fraction.One,LeafAreaIndex.Of(Fraction.Zero),Meter.Zero,true, Meter.Create(0.008)));
        var initial = new UnifiedCell2mDynamic[n*n];
        void Set(int x, double q) => initial[10*n+x] = new UnifiedCell2mDynamic(Meter.Zero,Meter.Zero,
            Meter.Create(0.5),Meter.Zero,Fraction.Zero,Fraction.Of(q),Meter.Zero,Meter.Zero);
        Set(9,-0.25);
        Set(10,0.75);
        Set(11,0.5);
        Set(13,2.0);
        using var gpu = new GpuWatershedCompute();
        gpu.LoadSubBasin(new UnifiedBasinStaticGrid(descriptor,cells),initial);
        gpu.PublishResidentHydrology();
        gpu.MeasureSection(Meter.Zero,Meter.Zero,Fraction.Zero,Fraction.One,out Meter width,out var flow);
        Assert.Equal(Meter.Create(6),width);
        Assert.Equal(DischargeM3PerSec.M3PerSec(2),flow);
    }

    [Fact]
    public void Watershed2m_SubcellGrooveCrossesMixedFaceButStopsAtRockLip()
    {
        const int width = 32, source = 10*width+10;
        var area = AreaM2.SquareMeters(4*width*width);
        var descriptor = new UnifiedSubBasinDescriptor(
            UnifiedSubBasinId.FromPourPoint(1,1),
            Meter.Create(-21), Meter.Create(-21), width, width, WorldGrid.L0Meters, area, area,
            width*width, 30,30, Meter.Create(2846), Meter.Create(2850), Meter.Create(2850),
            outletControlAslMeters: Meter.Create(2845), outletControlDistanceMeters: WorldGrid.L3Meters);
        static UnifiedCell2mStatic Rock(int y) => new(Meter.Create(y), Meter.Zero, Fraction.Zero,
            Fraction.One, Fraction.Zero, Fraction.Zero, Fraction.One,
            LeafAreaIndex.Of(Fraction.Zero), Meter.Zero, true, Meter.Create(0.008));
        var cells = new UnifiedCell2mStatic[width*width];
        Array.Fill(cells, Rock(2850));
        var initial = new UnifiedCell2mDynamic[cells.Length];
        var patches = new Dictionary<int,RefinedBedPatch>();
        for (int i=0; i<3; ++i)
        {
            cells[source+i] = Rock(2847);
            int n = i==1 ? 4 : 8;
            var bed = new BedDeparture[n*n];
            // One quarter of the bed lies 30 cm below the mean. The third
            // groove is on the opposite bank, so the shared edge is closed.
            for (int k=0; k<n*n; ++k)
                bed[k] = new BedDeparture(Meter.Create(k/n/(n/4)==(i==2 ? 3 : 0) ? -0.30 : 0.10), Meter.Zero);
            patches[source+i] = new RefinedBedPatch(n,bed);
        }
        initial[source] = new UnifiedCell2mDynamic(Meter.Zero,Meter.Zero,Meter.Create(0.05),
            Meter.Zero,Fraction.Zero,Fraction.Zero,Meter.Zero,Meter.Zero);
        using var gpu = new GpuWatershedCompute();
        gpu.LoadSubBasin(new UnifiedBasinStaticGrid(descriptor,cells,new RefinedBed(patches)),initial);
        string path = Path.Combine(Path.GetTempPath(), Path.GetRandomFileName());
        try
        {
            Assert.True(gpu.SaveToDiskCache(path,42,274));
            Assert.True(gpu.TryLoadFromDiskCache(path,42,274,Meter.Zero,Meter.Zero,out _));
            Assert.Equal(descriptor.OutletControlAslMeters,gpu.ActiveDescriptor!.OutletControlAslMeters);
            Assert.Equal(descriptor.OutletControlDistanceMeters,gpu.ActiveDescriptor.OutletControlDistanceMeters);
        }
        finally { File.Delete(path); File.Delete(path + ".tmp"); }
        gpu.PublishResidentHydrology();
        Assert.True(gpu.TrySampleSurfaceStageAt(Meter.Zero,Meter.Zero,out Meter stage));
        Assert.InRange(stage.Meters().ToDisplayDouble(),2846.899,2846.901);
        gpu.AdvanceCanonicalMinutes(1,new RockiesWeatherModel(),WorldTimeSeconds.Seconds(0));
        var state = gpu.ReadBackFullDynamicState();
        Assert.True(state[source+1].SurfaceDepthMeters > Meter.Zero);
        Assert.Equal(Meter.Zero,state[source+2].SurfaceDepthMeters);
        Assert.InRange((state[source].SurfaceDepthMeters+state[source+1].SurfaceDepthMeters).Meters().ToDisplayDouble()*4,0.19999,0.20001);
        gpu.PublishResidentHydrology();
        var children = new Meter[16];
        Assert.False(gpu.TryReadWetDepths(Meter.Create(4),Meter.Zero,children),
            $"Blocked storage {state[source+2].SurfaceDepthMeters.Meters().ToDisplayDouble():R}, children {string.Join(",",children.Select(c=>c.Meters().ToDisplayDouble()))}");
        Assert.True(gpu.TryReadWetDepths(Meter.Create(2),Meter.Zero,children));
        Assert.All(children.Take(4),h=>Assert.True(h > Meter.Zero));
        Assert.All(children.Skip(4),h=>Assert.Equal(Meter.Zero,h));
        // The same receiving footprint has a wet low row and a dry high bank.
        Assert.True(gpu.TrySampleSurfaceStageAt(Meter.Create(2.25),Meter.Create(-0.75),out _));
        Assert.False(gpu.TrySampleSurfaceStageAt(Meter.Create(2.25),Meter.Create(0.75),out _));
        Assert.InRange(Math.Abs(children.Sum(h=>h.Meters().ToDisplayDouble())*0.25 -
            4*state[source+1].SurfaceDepthMeters.Meters().ToDisplayDouble()),0,1e-6);
        try
        {
            Assert.True(gpu.SaveToDiskCache(path,42,274));
            Assert.True(gpu.TryLoadFromDiskCache(path,42,274,Meter.Zero,Meter.Zero,out _));
            gpu.PublishResidentHydrology();
            var restored = new Meter[16];
            Assert.True(gpu.TryReadWetDepths(Meter.Create(2),Meter.Zero,restored));
            Assert.Equal(children,restored);
        }
        finally { File.Delete(path); File.Delete(path + ".tmp"); }
    }

    [Fact]
    public void Watershed2m_InteriorPoolsAndOffsetMouthConserveVolumeThroughReplay()
    {
        // Two shallow depressions in impermeable bedrock isolate surface storage from
        // discharge through a two-cell mouth. Both lie off the coarse cell centers.
        const int width = 64;
        const int inlet = 12 * width + 9;
        const int secondInlet = 12 * width + 11;
        const int mouth = 45 * width + width - 1;
        var area = AreaM2.SquareMeters(width * width * 4);
        var descriptor = new UnifiedSubBasinDescriptor(
            UnifiedSubBasinId.FromPourPoint(1, 1),
            Meter.Create(-27), Meter.Create(-27), width, width, WorldGrid.L0Meters, area, area,
            width * width, width - 1, 45, Meter.Create(2847), Meter.Create(2850), Meter.Create(2847),
            outflowCells: new[] { mouth, mouth + width },
            outletControlAslMeters: Meter.Create(2846), outletControlDistanceMeters: WorldGrid.L0Meters,
            outletStepX: 1);
        static UnifiedCell2mStatic Rock(double elevation) => new(
            Meter.Create(elevation), Meter.Zero, Fraction.Zero, Fraction.One, Fraction.Zero,
            Fraction.Zero, Fraction.One, LeafAreaIndex.Of(Fraction.Zero), Meter.Zero, true, Meter.Create(0.008));
        var cells = new UnifiedCell2mStatic[width * width];
        Array.Fill(cells, Rock(2850));
        cells[inlet] = cells[secondInlet] = cells[mouth] = cells[mouth + width] = Rock(2847);
        var initial = new UnifiedCell2mDynamic[cells.Length];
        initial[mouth] = initial[mouth + width] = new UnifiedCell2mDynamic(
            Meter.Zero, Meter.Zero, Meter.Create(0.5), Meter.Zero,
            Fraction.Zero, Fraction.Zero, Meter.Zero, Meter.Zero);

        using var gpu = new GpuWatershedCompute();
        gpu.LoadSubBasin(new UnifiedBasinStaticGrid(descriptor, cells), initial);
        string cachePath = Path.Combine(Path.GetTempPath(), Path.GetRandomFileName());
        try
        {
            Assert.True(gpu.SaveToDiskCache(cachePath, 42, 274));
            Assert.True(gpu.TryLoadFromDiskCache(cachePath, 42, 274, Meter.Zero, Meter.Zero, out _));
            Assert.Equal(descriptor.OutflowCells, gpu.ActiveDescriptor!.OutflowCells);
            gpu.PublishResidentHydrology();
            // Distant wet and dry cells must both be readable in the same snapshot.
            Assert.True(gpu.TrySampleSurfaceStageAt(Meter.Create(100), Meter.Create(64), out Meter remote));
            Assert.InRange(remote.Meters().ToDisplayDouble(), 2847.499, 2847.501);
            Assert.True(gpu.TrySampleAt(Meter.Create(-8), Meter.Create(-2), out _, out _, out Meter dry,
                out _, out _, out _));
            Assert.Equal(Meter.Zero, dry);
        }
        finally
        {
            File.Delete(cachePath);
            File.Delete(cachePath + ".tmp");
        }

        initial[inlet] = WatershedExperiment.Store(depth: 0.1125);
        initial[secondInlet] = WatershedExperiment.Store(depth: 0.0375);
        gpu.LoadSubBasin(new UnifiedBasinStaticGrid(descriptor,cells),initial);
        var weather = new RockiesWeatherModel { Override = RockiesWeatherOverride.ClearWarm };
        for (int minute=0;minute<2;++minute)
        {
            gpu.AdvanceCanonicalMinutes(1,weather,WorldTimeSeconds.Seconds(minute*60));
            var state=gpu.ReadBackFullDynamicState();
            Assert.InRange(Math.Abs(WatershedExperiment.AccountedWaterM3(state)-4.6),0,1e-4);
            gpu.PublishResidentHydrology();
            Assert.True(gpu.TrySampleSurfaceStageAt(Meter.Create(-8),Meter.Create(-2),out Meter stage));
            Assert.InRange(stage.Meters().ToDisplayDouble(),2847.112,2847.113);
            Assert.InRange(state[inlet].SurfaceDepthMeters.Meters().ToDisplayDouble()*4,0.449,0.451);
            Assert.InRange(state[secondInlet].SurfaceDepthMeters.Meters().ToDisplayDouble()*4,0.149,0.151);
            double exported=(state[mouth].LossAccumMeters+state[mouth+width].LossAccumMeters).Meters().ToDisplayDouble()*4;
            double stored=(state[mouth].SurfaceDepthMeters+state[mouth+width].SurfaceDepthMeters).Meters().ToDisplayDouble()*4;
            Assert.True(exported>3.9);
            Assert.InRange(stored+exported,3.999,4.001);
        }
        var replayed=gpu.ReadBackFullDynamicState();
        gpu.LoadSubBasin(new UnifiedBasinStaticGrid(descriptor,cells),initial);
        gpu.RunWinterSpinupGpu(weather,startDayOfYear:274,targetDayOfYear:274,
            targetHourOfDay:2.0/60,targetWorldTimeSec:120);
        var spun=gpu.ReadBackFullDynamicState();
        foreach(int i in new[]{inlet,secondInlet,mouth,mouth+width})
            Assert.Equal(replayed[i].SurfaceDepthMeters,spun[i].SurfaceDepthMeters);
    }

    [Fact]
    public void Watershed2m_RealVulkanGpu_ConservesMassAndCompositesRidgelineClipmap()
    {
        using var gpuWatershed = new GpuWatershedCompute();

        // 1. Real Vulkan GPU 2 m vertical + SWE mass conservation
        GpuWatershedCompute.GpuInvariantResult massRes = gpuWatershed.VerifyGpuMassConservation();
        _output.WriteLine(massRes.Summary);
        Assert.True(massRes.Passed, $"GPU watershed mass conservation failed: {massRes.Summary}");
        Assert.True(massRes.RelMassErr < 1e-6,
            $"Expected relative mass conservation error < 1e-6, got {massRes.RelMassErr:E3}.");

        // 2. Multi-subbasin ridgeline clipmap compositing across two adjacent sub-basins
        bool clipOk = gpuWatershed.VerifyMultiSubBasinRidgelineClipmap(
            out int compositedBasins, out int westNonZeroTexels, out int eastNonZeroTexels);
        _output.WriteLine(
            $"Ridgeline clipmap compositing: ok={clipOk} basins={compositedBasins} westWet={westNonZeroTexels} eastWet={eastNonZeroTexels}");
        Assert.True(clipOk,
            $"Expected 2-basin ridgeline clipmap compositing to succeed (basins={compositedBasins}, west={westNonZeroTexels}, east={eastNonZeroTexels}).");
        Assert.Equal(2, compositedBasins);
        Assert.True(westNonZeroTexels > 100 && eastNonZeroTexels > 100);
    }

    [Fact]
    [Trait("Category", "LongRunning")]
    public void Watershed2m_RoutedCreek_ReportsWaterOnlyAboveTheActualBank()
    {
        using var gpuWatershed = new GpuWatershedCompute();
        using TerrainField terrain = TestTerrainCache.CreateWithCachedStageB(20260412);
        StageBCoverageManager stageB = terrain.LocalFluvialErosion.StageBCoverage;
        stageB.GetL7SubBasins(WorldGrid.L7Meters, Meter.Zero, out var basins, out _);
        UnifiedSubBasinDescriptor desc = basins
            .Where(b => b.InBasinCellCount >= 50_000 && b.InBasinCellCount <= 2_000_000)
            .OrderBy(b => b.InBasinCellCount)
            .First();
        terrain.EnsureStageBActiveSubBasinAround(
            desc.CellCenterWorldXMeters(desc.PourPointCellX),
            desc.CellCenterWorldZMeters(desc.PourPointCellZ));
        UnifiedBasinStaticGrid staticGrid = UnifiedWatershedPartition.BuildRoutingGrid(terrain, desc);

        // A uniform runoff pulse over saturated soil starts the entire basin
        // from the same forcing. Let the flow solution choose the sample site.
        int n = staticGrid.Count;
        var initDyn = new UnifiedCell2mDynamic[n];
        for (int i = 0; i < n; i++)
        {
            UnifiedCell2mStatic cell = staticGrid.GetCell(i);
            if (!cell.InBasin) continue;
            initDyn[i] = new UnifiedCell2mDynamic(
                Meter.Zero, cell.RegolithDepthMeters * UnifiedWatershedConstants.ThetaE,
                Meter.Create(0.02), Meter.Zero, Fraction.Zero, Fraction.Zero, Meter.Zero, Meter.Zero);
        }
        gpuWatershed.LoadSubBasin(staticGrid, initDyn, clearOthers: true);
        gpuWatershed.AdvanceCanonicalMinutes(1, new RockiesWeatherModel(), WorldTimeSeconds.Seconds(0));
        gpuWatershed.PublishResidentHydrology();
        var routed = gpuWatershed.ReadBackFullDynamicState();
        int bestIdx = -1;
        Meter bestDepth = Meter.Zero;
        for (int i = 0; i < n; i++)
        {
            if (!staticGrid.GetCell(i).InBasin || routed[i].SurfaceDepthMeters <= bestDepth) continue;
            int logical = staticGrid.Logical(i);
            int gx = logical % desc.GridWidth, gz = logical / desc.GridWidth;
            if (gx <= 12 || gx >= desc.GridWidth - 12 || gz <= 12 || gz >= desc.GridHeight - 12) continue;
            long l3x = desc.OriginL3Ix + gx / StageBL3Container.SideL0;
            long l3z = desc.OriginL3Iz + gz / StageBL3Container.SideL0;
            if (!StageBCoverageManager.OwnsPublicPage(desc, l3x, l3z)) continue;
            bestDepth = routed[i].SurfaceDepthMeters;
            bestIdx = logical;
        }
        Assert.True(bestIdx >= 0 && bestDepth > Meter.Create(0.05), $"Expected runoff convergence, got {bestDepth}.");

        int bestGx = bestIdx % desc.GridWidth;
        int bestGz = bestIdx / desc.GridWidth;
        Meter creekX = desc.CellCenterWorldXMeters(bestGx);
        Meter creekZ = desc.CellCenterWorldZMeters(bestGz);

        terrain.AttachUnified2mHydrology(gpuWatershed);
        try
        {
            // Passive observation must leave the routed water surface intact.
            terrain.DynamicWater.UpdateFocus(creekX, creekZ, Meter.Create(24.0), Meter.Create(48.0));

            // Cross-section perpendicular to local flow direction: verify eta > bed holds everywhere water is reported
            // and no perched bank water appears on elevated dry banks above the channel water stage.
            WaterSample centerWater = terrain.WaterAt(creekX, creekZ);
            Assert.True(centerWater.IsSubmerged && centerWater.WaterDepthMeters.Meters().ToDisplayDouble() > 0.01,
                $"Expected live 2 m GPU WaterAt to report submerged creek at ({creekX.Meters().ToDisplayDouble():F1}, {creekZ.Meters().ToDisplayDouble():F1}), got depth={centerWater.WaterDepthMeters.Meters().ToDisplayDouble():F4} m.");

            double dirX = centerWater.FlowDirX.ToDisplayDouble();
            double dirZ = centerWater.FlowDirZ.ToDisplayDouble();
            double len = Math.Sqrt(dirX * dirX + dirZ * dirZ);
            double perpX = len > 1e-6 ? -dirZ / len : 1.0;
            double perpZ = len > 1e-6 ? dirX / len : 0.0;

            int wetSamples = 0;
            int perchedViolations = 0;
            double maxStaticStageDepthMismatch = 0.0;
            double maxDynamicStageDepthMismatch = 0.0;
            double cxM = creekX.Meters().ToDisplayDouble();
            double czM = creekZ.Meters().ToDisplayDouble();

            for (double t = -12.0; t <= 12.0; t += 0.5)
            {
                Meter px = Meter.Create(cxM + perpX * t);
                Meter pz = Meter.Create(czM + perpZ * t);
                Meter bedM = terrain.ElevationAt(px, pz);
                double bedValM = bedM.Meters().ToDisplayDouble();

                // 3a. Direct live 2 m GPU TerrainField.SampleWatershedWater (exact eta - bed, zero perched bank water)
                WaterSample wsStatic = terrain.SampleWatershedWater(px, pz);
                double staticDepthM = wsStatic.WaterDepthMeters.Meters().ToDisplayDouble();
                if (staticDepthM > 0.005)
                {
                    double staticMismatch = Math.Abs((wsStatic.WaterSurfaceMeters.Meters().ToDisplayDouble() - bedValM) - staticDepthM);
                    if (staticMismatch > maxStaticStageDepthMismatch)
                        maxStaticStageDepthMismatch = staticMismatch;
                }

                // 3b. Live TerrainField.WaterAt coupled with active 0.25 m DynamicWaterField
                WaterSample ws = terrain.WaterAt(px, pz);
                double depthM = ws.WaterDepthMeters.Meters().ToDisplayDouble();

                if (depthM > 0.005)
                {
                    wetSamples++;
                    double surfM = ws.WaterSurfaceMeters.Meters().ToDisplayDouble();
                    // Terrain elevation excludes the solid rock rising above the soil.
                    double liftM = terrain.DynamicWater.TrySampleDynamic(px, pz, out var live)
                        ? live.ObstacleLiftMeters.Meters().ToDisplayDouble() : 0;
                    double mismatch = Math.Abs((surfM - bedValM - liftM) - depthM);
                    if (mismatch > maxDynamicStageDepthMismatch)
                        maxDynamicStageDepthMismatch = mismatch;

                    if (gpuWatershed.TrySampleSurfaceStageAt(px, pz, out Meter etaAsl))
                    {
                        double etaLocal = (etaAsl - terrain.ValleyDatumAslMeters).Meters().ToDisplayDouble();
                        if (etaLocal <= bedValM + 1e-4)
                            perchedViolations++;
                    }
                }
            }

            _output.WriteLine(
                $"Live 2m GPU cross-section at ({cxM:F1}, {czM:F1}): centerDepth={centerWater.WaterDepthMeters.Meters().ToDisplayDouble():F3}m " +
                $"wetSamples={wetSamples} perchedViolations={perchedViolations} " +
                $"maxStaticMismatch={maxStaticStageDepthMismatch:E2}m maxDynMismatch={maxDynamicStageDepthMismatch:E2}m");

            Assert.True(wetSamples >= 1, "Expected at least 1 wet sample across creek cross-section.");
            Assert.Equal(0, perchedViolations);
            Assert.True(maxStaticStageDepthMismatch < 1e-4,
                $"Expected live 2 m GPU SampleWatershedWater (WaterSurface - Bed) to match Depth to < 1e-4 m, got {maxStaticStageDepthMismatch:E3} m.");
            Assert.True(maxDynamicStageDepthMismatch < 0.08,
                $"Expected coupled DynamicWaterField WaterSurface - Bed to match Depth within 0.25 m cell quantization (< 8 cm), got {maxDynamicStageDepthMismatch:F4} m.");
        }
        finally
        {
            terrain.AttachUnified2mHydrology(null);
        }
    }
}
