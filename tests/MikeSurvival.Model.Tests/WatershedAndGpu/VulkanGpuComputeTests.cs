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

    private static UnifiedCell2mStatic Rock(double elevAslMeters)
        => WatershedExperiment.Rock(elevAslMeters, d50Meters: 0.008);

    private static UnifiedSubBasinDescriptor FindRoutedCreekBasin(StageBCoverageManager stageB)
    {
        foreach ((long sx, long sz) in new (long, long)[] { (1, 0), (0, 0), (-1, 0), (0, 1), (0, -1) })
        {
            stageB.GetL7SubBasins(
                WorldGrid.L7Meters * Fraction.Of(sx),
                WorldGrid.L7Meters * Fraction.Of(sz),
                out List<UnifiedSubBasinDescriptor> basins,
                out _);
            UnifiedSubBasinDescriptor? match = basins
                .Where(b => b.InBasinCellCount is >= 50_000L and <= 2_000_000L)
                .OrderBy(b => b.InBasinCellCount)
                .FirstOrDefault();
            if (match != null)
                return match;
        }

        throw new InvalidOperationException("No mid-sized natural basin was found for routed creek verification.");
    }

    [Fact]
    public void Watershed2m_SectionIntegratesCountercurrentsAndStopsAtAnIsland()
    {
        const int n = 32;
        UnifiedSubBasinDescriptor descriptor = WatershedExperiment.CreateBoxDescriptor(
            id: UnifiedSubBasinId.FromPourPoint(1, 1),
            originXMeters: Meter.Create(-21),
            originZMeters: Meter.Create(-21),
            gridWidth: n,
            gridHeight: n,
            minElevAslMeters: Meter.Create(2846),
            maxElevAslMeters: Meter.Create(2850),
            pourPointElevAslMeters: Meter.Create(2850),
            pourPointCellX: 30,
            pourPointCellZ: 30);
        UnifiedCell2mStatic[] cells = Enumerable.Repeat(Rock(2850), n * n).ToArray();
        var initial = new UnifiedCell2mDynamic[n * n];

        void SetDischarge(int x, double unitDischargeM2PerSec) => initial[10 * n + x] = new UnifiedCell2mDynamic(
            snowWaterEquivalentMeters: Meter.Zero,
            soilWaterMeters: Meter.Zero,
            surfaceDepthMeters: Meter.Create(0.5),
            cumInfilMeters: Meter.Zero,
            qxM2PerSec: UnitDischargeM2PerSec.Zero,
            qzM2PerSec: UnitDischargeM2PerSec.M2PerSec(unitDischargeM2PerSec),
            canopyStoreMeters: Meter.Zero,
            lossAccumMeters: Meter.Zero);

        SetDischarge(9, -0.25);
        SetDischarge(10, 0.75);
        SetDischarge(11, 0.5);
        SetDischarge(13, 2.0);

        using var gpu = new GpuWatershedCompute();
        gpu.LoadSubBasin(new UnifiedBasinStaticGrid(descriptor, cells), initial);
        gpu.PublishResidentHydrology();
        gpu.MeasureSection(Meter.Zero, Meter.Zero, Fraction.Zero, Fraction.One, out Meter width, out DischargeM3PerSec flow);
        Assert.Equal(Meter.Create(6), width);
        Assert.Equal(DischargeM3PerSec.M3PerSec(2), flow);
    }

    [Fact]
    public void Watershed2m_SubcellGrooveCrossesMixedFaceButStopsAtRockLip()
    {
        const int width = 32;
        const int source = 10 * width + 10;
        UnifiedSubBasinDescriptor descriptor = WatershedExperiment.CreateBoxDescriptor(
            id: UnifiedSubBasinId.FromPourPoint(1, 1),
            originXMeters: Meter.Create(-21),
            originZMeters: Meter.Create(-21),
            gridWidth: width,
            gridHeight: width,
            minElevAslMeters: Meter.Create(2846),
            maxElevAslMeters: Meter.Create(2850),
            pourPointElevAslMeters: Meter.Create(2850),
            pourPointCellX: 30,
            pourPointCellZ: 30,
            outletFaces: [new UnifiedOutletFace(30 * width + 30, 0, 0, Meter.Create(2845), WorldGrid.L3Meters)]);
        UnifiedCell2mStatic[] cells = Enumerable.Repeat(Rock(2850), width * width).ToArray();
        var initial = new UnifiedCell2mDynamic[cells.Length];
        var patches = new Dictionary<int, RefinedBedPatch>();
        for (int i = 0; i < 3; ++i)
        {
            cells[source + i] = Rock(2847);
            int n = i == 1 ? 4 : 8;
            var bed = new BedDeparture[n * n];
            // One quarter of the bed lies 30 cm below the mean. The third
            // groove is on the opposite bank, so the shared edge is closed.
            for (int k = 0; k < n * n; ++k)
                bed[k] = new BedDeparture(Meter.Create(k / n / (n / 4) == (i == 2 ? 3 : 0) ? -0.30 : 0.10), Meter.Zero);
            patches[source + i] = new RefinedBedPatch(n, bed);
        }

        initial[source] = WatershedExperiment.Store(surfaceDepthMeters: 0.05);
        using var gpu = new GpuWatershedCompute();
        gpu.LoadSubBasin(new UnifiedBasinStaticGrid(descriptor, cells, new RefinedBed(patches)), initial);

        using (var cache = new TempCacheFile())
        {
            Assert.True(gpu.SaveToDiskCache(cache.Path, 42, 274));
            Assert.True(gpu.TryLoadFromDiskCache(cache.Path, 42, 274, Meter.Zero, Meter.Zero, out _));
            Assert.Equal(descriptor.OutletSillAslMeters, gpu.ActiveDescriptor!.OutletSillAslMeters);
            Assert.Equal(descriptor.OutletControlDistanceMeters, gpu.ActiveDescriptor.OutletControlDistanceMeters);
        }

        gpu.PublishResidentHydrology();
        Assert.True(gpu.TrySampleSurfaceStageAt(Meter.Zero, Meter.Zero, out Meter stage));
        Assert.InRange(stage.Meters().ToDisplayDouble(), 2846.899, 2846.901);

        gpu.AdvanceCanonicalMinutes(1, WatershedExperiment.SummerNoon(), WorldTimeSeconds.Zero);
        UnifiedCell2mDynamic[] state = gpu.ReadBackFullDynamicState();
        Assert.True(state[source + 1].SurfaceDepthMeters > Meter.Zero);
        Assert.Equal(Meter.Zero, state[source + 2].SurfaceDepthMeters);
        Assert.InRange(
            (state[source].SurfaceDepthMeters + state[source + 1].SurfaceDepthMeters).Meters().ToDisplayDouble() * 4,
            0.19999,
            0.20001);

        gpu.PublishResidentHydrology();
        var children = new Meter[16];
        Assert.False(gpu.TryReadWetDepths(Meter.Create(4), Meter.Zero, children),
            $"Blocked storage {state[source + 2].SurfaceDepthMeters.Meters().ToDisplayDouble():R}, children {string.Join(",", children.Select(c => c.Meters().ToDisplayDouble()))}");
        Assert.True(gpu.TryReadWetDepths(Meter.Create(2), Meter.Zero, children));
        Assert.All(children.Take(4), depth => Assert.True(depth > Meter.Zero));
        Assert.All(children.Skip(4), depth => Assert.Equal(Meter.Zero, depth));
        // The same receiving footprint has a wet low row and a dry high bank.
        Assert.True(gpu.TrySampleSurfaceStageAt(Meter.Create(2.25), Meter.Create(-0.75), out _));
        Assert.False(gpu.TrySampleSurfaceStageAt(Meter.Create(2.25), Meter.Create(0.75), out _));
        Assert.InRange(
            Math.Abs(children.Sum(h => h.Meters().ToDisplayDouble()) * 0.25
                - 4 * state[source + 1].SurfaceDepthMeters.Meters().ToDisplayDouble()),
            0,
            1e-6);

        using (var cache = new TempCacheFile())
        {
            Assert.True(gpu.SaveToDiskCache(cache.Path, 42, 274));
            Assert.True(gpu.TryLoadFromDiskCache(cache.Path, 42, 274, Meter.Zero, Meter.Zero, out _));
            gpu.PublishResidentHydrology();
            var restored = new Meter[16];
            Assert.True(gpu.TryReadWetDepths(Meter.Create(2), Meter.Zero, restored));
            Assert.Equal(children, restored);
        }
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
        UnifiedSubBasinDescriptor descriptor = WatershedExperiment.CreateBoxDescriptor(
            id: UnifiedSubBasinId.FromPourPoint(1, 1),
            originXMeters: Meter.Create(-27),
            originZMeters: Meter.Create(-27),
            gridWidth: width,
            gridHeight: width,
            minElevAslMeters: Meter.Create(2847),
            maxElevAslMeters: Meter.Create(2850),
            pourPointElevAslMeters: Meter.Create(2847),
            pourPointCellX: width - 1,
            pourPointCellZ: 45,
            outletFaces:
            [
                new UnifiedOutletFace(mouth, 1, 0, Meter.Create(2846), WorldGrid.L0Meters),
                new UnifiedOutletFace(mouth + width, 1, 0, Meter.Create(2846), WorldGrid.L0Meters),
            ]);
        UnifiedCell2mStatic[] cells = Enumerable.Repeat(Rock(2850), width * width).ToArray();
        cells[inlet] = cells[secondInlet] = cells[mouth] = cells[mouth + width] = Rock(2847);
        var initial = new UnifiedCell2mDynamic[cells.Length];
        initial[mouth] = initial[mouth + width] = WatershedExperiment.Store(surfaceDepthMeters: 0.5);

        using var gpu = new GpuWatershedCompute();
        gpu.LoadSubBasin(new UnifiedBasinStaticGrid(descriptor, cells), initial);
        using (var cache = new TempCacheFile())
        {
            Assert.True(gpu.SaveToDiskCache(cache.Path, 42, 274));
            Assert.True(gpu.TryLoadFromDiskCache(cache.Path, 42, 274, Meter.Zero, Meter.Zero, out _));
            Assert.Equal(descriptor.OutflowCells, gpu.ActiveDescriptor!.OutflowCells);
            gpu.PublishResidentHydrology();
            // Distant wet and dry cells must both be readable in the same snapshot.
            Assert.True(gpu.TrySampleSurfaceStageAt(Meter.Create(100), Meter.Create(64), out Meter remote));
            Assert.InRange(remote.Meters().ToDisplayDouble(), 2847.499, 2847.501);
            Assert.True(gpu.TrySampleAt(Meter.Create(-8), Meter.Create(-2), out _, out _, out Meter dry,
                out _, out _, out _));
            Assert.Equal(Meter.Zero, dry);
        }

        initial[inlet] = WatershedExperiment.Store(surfaceDepthMeters: 0.1125);
        initial[secondInlet] = WatershedExperiment.Store(surfaceDepthMeters: 0.0375);
        gpu.LoadSubBasin(new UnifiedBasinStaticGrid(descriptor, cells), initial);
        RockiesWeatherModel weather = WatershedExperiment.SummerNoon();
        for (int minute = 0; minute < 2; ++minute)
        {
            gpu.AdvanceCanonicalMinutes(1, weather, WorldTimeSeconds.Seconds(minute * 60));
            UnifiedCell2mDynamic[] state = gpu.ReadBackFullDynamicState();
            Assert.InRange(Math.Abs(WatershedExperiment.AccountedWaterM3(state) - 4.6), 0, 1e-4);
            gpu.PublishResidentHydrology();
            Assert.True(gpu.TrySampleSurfaceStageAt(Meter.Create(-8), Meter.Create(-2), out Meter stage));
            Assert.InRange(stage.Meters().ToDisplayDouble(), 2847.112, 2847.113);
            Assert.InRange(state[inlet].SurfaceDepthMeters.Meters().ToDisplayDouble() * 4, 0.449, 0.451);
            Assert.InRange(state[secondInlet].SurfaceDepthMeters.Meters().ToDisplayDouble() * 4, 0.149, 0.151);
            double exported = (state[mouth].LossAccumMeters + state[mouth + width].LossAccumMeters).Meters().ToDisplayDouble() * 4;
            double stored = (state[mouth].SurfaceDepthMeters + state[mouth + width].SurfaceDepthMeters).Meters().ToDisplayDouble() * 4;
            Assert.True(exported > 3.9);
            Assert.InRange(stored + exported, 3.999, 4.001);
        }

        UnifiedCell2mDynamic[] replayed = gpu.ReadBackFullDynamicState();
        gpu.LoadSubBasin(new UnifiedBasinStaticGrid(descriptor, cells), initial);
        gpu.RunWinterSpinupGpu(weather, startDayOfYear: 274, targetDayOfYear: 274,
            targetHourOfDay: 2.0 / 60, targetWorldTimeSec: 120);
        UnifiedCell2mDynamic[] spun = gpu.ReadBackFullDynamicState();
        foreach (int index in new[] { inlet, secondInlet, mouth, mouth + width })
            Assert.Equal(replayed[index].SurfaceDepthMeters, spun[index].SurfaceDepthMeters);
    }

    [Fact]
    [Trait("Category", "LongRunning")]
    public void Watershed2m_RoutedCreek_ReportsWaterOnlyAboveTheActualBank()
    {
        using var gpuWatershed = new GpuWatershedCompute();
        using TerrainField terrain = TestTerrainCache.CreateWithCachedStageB(20260412);
        UnifiedSubBasinDescriptor desc = FindRoutedCreekBasin(terrain.StageBCoverage);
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
            if (!cell.InBasin)
                continue;
            initDyn[i] = new UnifiedCell2mDynamic(
                snowWaterEquivalentMeters: Meter.Zero,
                soilWaterMeters: cell.RegolithDepthMeters * UnifiedWatershedConstants.ThetaEFrac,
                surfaceDepthMeters: Meter.Create(0.02),
                cumInfilMeters: Meter.Zero,
                qxM2PerSec: UnitDischargeM2PerSec.Zero,
                qzM2PerSec: UnitDischargeM2PerSec.Zero,
                canopyStoreMeters: Meter.Zero,
                lossAccumMeters: Meter.Zero);
        }

        gpuWatershed.LoadSubBasin(staticGrid, initDyn, clearOthers: true);
        gpuWatershed.AdvanceCanonicalMinutes(1, WatershedExperiment.SummerNoon(), WorldTimeSeconds.Zero);
        gpuWatershed.PublishResidentHydrology();
        UnifiedCell2mDynamic[] routed = gpuWatershed.ReadBackFullDynamicState();

        int bestIdx = -1;
        Meter bestDepth = Meter.Zero;
        for (int i = 0; i < n; i++)
        {
            if (!staticGrid.GetCell(i).InBasin || routed[i].SurfaceDepthMeters <= bestDepth)
                continue;
            int logical = staticGrid.Logical(i);
            int gx = logical % desc.GridWidth;
            int gz = logical / desc.GridWidth;
            if (gx <= 12 || gx >= desc.GridWidth - 12 || gz <= 12 || gz >= desc.GridHeight - 12)
                continue;
            long l3x = desc.OriginL3Ix + gx / StageBL3Container.SideL0;
            long l3z = desc.OriginL3Iz + gz / StageBL3Container.SideL0;
            if (!StageBCoverageManager.OwnsPublicPage(desc, l3x, l3z))
                continue;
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

            // Cross-section perpendicular to local flow direction: verify water surface > bed everywhere water is reported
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
            int checkedStageSamples = 0;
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

                // Direct live 2 m GPU TerrainField.SampleWatershedWater (exact stage - bed, zero perched bank water)
                WaterSample wsStatic = terrain.SampleWatershedWater(px, pz);
                double staticDepthM = wsStatic.WaterDepthMeters.Meters().ToDisplayDouble();
                if (staticDepthM > 0.005)
                {
                    double staticMismatch = Math.Abs((wsStatic.WaterSurfaceMeters.Meters().ToDisplayDouble() - bedValM) - staticDepthM);
                    if (staticMismatch > maxStaticStageDepthMismatch)
                        maxStaticStageDepthMismatch = staticMismatch;
                }

                // Live TerrainField.WaterAt coupled with active 0.25 m DynamicWaterField
                WaterSample ws = terrain.WaterAt(px, pz);
                double depthM = ws.WaterDepthMeters.Meters().ToDisplayDouble();

                if (depthM > 0.005)
                {
                    wetSamples++;
                    double surfM = ws.WaterSurfaceMeters.Meters().ToDisplayDouble();
                    // Terrain elevation excludes the solid rock rising above the soil.
                    double liftM = terrain.DynamicWater.TrySampleDynamic(px, pz, out DynamicWaterSample live)
                        ? live.ObstacleLiftMeters.Meters().ToDisplayDouble() : 0;
                    double mismatch = Math.Abs((surfM - bedValM - liftM) - depthM);
                    if (mismatch > maxDynamicStageDepthMismatch)
                        maxDynamicStageDepthMismatch = mismatch;

                    if (gpuWatershed.TrySampleSurfaceStageAt(px, pz, out Meter waterSurfaceAslMeters))
                    {
                        checkedStageSamples++;
                        double waterSurfaceLocalMeters = (waterSurfaceAslMeters - terrain.ValleyDatumAslMeters)
                            .Meters().ToDisplayDouble();
                        if (waterSurfaceLocalMeters <= bedValM + 1e-4)
                            perchedViolations++;
                    }
                    else
                    {
                        perchedViolations++;
                    }
                }
            }

            _output.WriteLine(
                $"Live 2m GPU cross-section at ({cxM:F1}, {czM:F1}): centerDepth={centerWater.WaterDepthMeters.Meters().ToDisplayDouble():F3}m " +
                $"wetSamples={wetSamples} checkedStage={checkedStageSamples} perchedViolations={perchedViolations} " +
                $"maxStaticMismatch={maxStaticStageDepthMismatch:E2}m maxDynMismatch={maxDynamicStageDepthMismatch:E2}m");

            Assert.True(wetSamples >= 1, "Expected at least 1 wet sample across creek cross-section.");
            Assert.True(checkedStageSamples >= 1, "Expected at least 1 wet sample with a live GPU surface stage.");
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
