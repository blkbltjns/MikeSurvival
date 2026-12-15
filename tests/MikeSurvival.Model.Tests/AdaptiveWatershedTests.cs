using MikeSurvival.GpuCompute;
using Xunit.Abstractions;

namespace MikeSurvival.Model.Tests;

[Collection("VulkanGpu")]
public sealed class AdaptiveWatershedTests(ITestOutputHelper output)
{
    private const int Seed = 20260412;
    private const double SolidArea = 0.5 * 0.5 * (1.0 - 0.35);

    private static double BilinearRainM3(RockiesWeatherModel weather, int side, WorldTimeSeconds startTime)
    {
        var pitch = WorldGrid.L6Meters;
        double f = side / pitch.Meters().ToDisplayDouble();
        double Rate(Meter x, Meter z) => weather.SampleAt(x, z, Meter.Create(2800), startTime)
            .PrecipRateMmPerHour.ToDisplayDouble();
        double mean = (1 - f) * (1 - f) * Rate(Meter.Zero, Meter.Zero)
            + f * (1 - f) * (Rate(pitch, Meter.Zero) + Rate(Meter.Zero, pitch))
            + f * f * Rate(pitch, pitch);
        return mean * 4.0 * side * side / 60000.0;
    }

    private static double[] ReadAllBedChanges(GpuWatershedCompute gpu, UnifiedBasinStaticGrid grid)
    {
        var basin = grid.Descriptor;
        var values = new double[grid.Count * 16];
        var changes = new Meter[16];
        for (int i = 0; i < grid.Count; i++)
        {
            int logical = grid.Logical(i);
            Meter x = basin.CellCenterWorldXMeters(logical % grid.GridWidth);
            Meter z = basin.CellCenterWorldZMeters(logical / grid.GridWidth);
            Assert.True(gpu.TryReadBedChanges(x, z, changes));
            for (int k = 0; k < 16; k++)
                values[16 * i + k] = changes[k].Meters().ToDisplayDouble();
        }
        return values;
    }

    [Fact]
    public void CalmHillslopeSheet_CoarsensPastTwoMetersAndReducesActiveCells()
    {
        const int side = 64, count = side * side;
        const double slope = 1.0 / 64.0;
        const double depth = 0.001;
        var area = AreaM2.SquareMeters(4 * count);
        var descriptor = new UnifiedSubBasinDescriptor(
            UnifiedSubBasinId.FromPourPoint(10, 10),
            Meter.Zero, Meter.Zero, side, side, WorldGrid.L0Meters,
            area, area, count, 0, 0,
            Meter.Create(2840), Meter.Create(2860), Meter.Create(2850),
            outflowCells: []);

        var cells = Enumerable.Range(0, count)
            .Select(i => WatershedExperiment.Bed(2850.0 - 2.0 * slope * (i % side)))
            .ToArray();
        var initial = Enumerable.Repeat(WatershedExperiment.Store(depth: depth), count).ToArray();
        var grid = new UnifiedBasinStaticGrid(descriptor, cells);

        using var gpu = new GpuWatershedCompute { ExerciseSparseStorage = true };
        gpu.LoadSubBasin(grid, initial);
        double initVol = WatershedExperiment.AccountedWaterM3(gpu.ReadBackFullDynamicState());
        gpu.AdvanceCanonicalMinutes(1, WatershedExperiment.SummerNoon(), WorldTimeSeconds.Zero);

        var stats = gpu.ReadAdaptiveStats();
        var end = gpu.ReadBackFullDynamicState();
        double endVol = WatershedExperiment.AccountedWaterM3(end);

        output.WriteLine(
            $"CalmHillslopeSheet: activeParents={stats.ActiveParents} activeCells={gpu.ActiveCellsCount} " +
            $"committed={gpu.CommittedWetSlots} L=[{string.Join(",", stats.Levels)}] K=[{string.Join(",", stats.Clocks)}]");

        // Verify genuine coarsening past 2 m into 4..16 m supercells (dramatically fewer than 16 * wetParents).
        Assert.Equal((uint)count, stats.ActiveParents);
        Assert.True(stats.Levels[3] + stats.Levels[4] + stats.Levels[5] > 0u,
            $"Expected 4..16 m supercell coarsening, got L=[{string.Join(",", stats.Levels)}].");
        Assert.True(gpu.ActiveCellsCount > 0 && gpu.ActiveCellsCount < count / 4,
            $"Expected active cell count well below 2 m parent count ({count}), got {gpu.ActiveCellsCount}.");
        Assert.True(gpu.ActiveCellsCount * 64 < 16 * count,
            $"Expected dramatic cell reduction vs uniform 0.5 m ({16 * count}), got {gpu.ActiveCellsCount}.");
        if (gpu.SupportsSparseStorage)
        {
            Assert.True(gpu.CommittedWetSlots < 16 * count / 4,
                $"Expected sparse committed slots well below uniform 0.5 m ({16 * count}), got {gpu.CommittedWetSlots}.");
        }

        // Exact water balance within 1 float32 depth ULP per parent.
        double precisionM3 = 4.0 * count * (MathF.BitIncrement((float)depth) - (float)depth);
        Assert.InRange(Math.Abs(endVol - initVol), 0.0, precisionM3);

        // Flow speed at the interior gauge matches Manning equilibrium on the smooth slope.
        double roughness = UnifiedWatershedConstants.ManningN.N().ToDisplayDouble();
        double gravity = UnifiedWatershedConstants.GravityMps2.ToDisplayDouble();
        double terminal = Math.Pow(depth, 2.0 / 3.0) * Math.Sqrt(slope) / roughness;
        double expectedSpeed = terminal * Math.Tanh(gravity * slope * 60.0 / terminal);

        var gauge = end[(side / 2) * side + (side / 2)];
        double gaugeH = gauge.SurfaceDepthMeters.Meters().ToDisplayDouble();
        double speedX = gauge.QxM2PerSec.ToDisplayDouble() / gaugeH;
        double speedZ = gauge.QzM2PerSec.ToDisplayDouble() / gaugeH;
        Assert.InRange(Math.Abs(speedX - expectedSpeed), 0.0, expectedSpeed * 0.02);
        Assert.InRange(Math.Abs(speedZ), 0.0, expectedSpeed * 0.001);
    }

    [Fact]
    public void ValleyStormAndCreek_PromotesActiveErodingChannelWhileKeepingHillslopesCoarse()
    {
        const int side = 64, count = side * side, midX = side / 2;
        const double creekSlope = 0.04;
        const double hillSlope = 0.03;
        const double soilThickness = 0.50;
        double thetaE = UnifiedWatershedConstants.ThetaE.ToDisplayDouble();
        var area = AreaM2.SquareMeters(4 * count);
        var descriptor = new UnifiedSubBasinDescriptor(
            UnifiedSubBasinId.FromPourPoint(11, 11),
            Meter.Zero, Meter.Zero, side, side, WorldGrid.L0Meters,
            area, area, count, midX, side - 1,
            Meter.Create(2840), Meter.Create(2860), Meter.Create(2845),
            outflowCells: []);

        var cells = new UnifiedCell2mStatic[count];
        var initial = new UnifiedCell2mDynamic[count];
        for (int z = 0; z < side; z++)
        for (int x = 0; x < side; x++)
        {
            int i = z * side + x;
            int dxCreek = Math.Abs(x - midX);
            double elev = 2850.0 - 2.0 * creekSlope * z + 2.0 * hillSlope * dxCreek;
            bool inCreekZone = dxCreek <= 2;
            double d50 = inCreekZone ? 0.001 : 0.05;
            cells[i] = WatershedExperiment.Bed(elev, soilThickness, d50: d50);
            double initH = (x == midX && z is >= 4 and <= 48) ? 0.12 : 0.001;
            initial[i] = WatershedExperiment.Store(depth: initH, soil: soilThickness * thetaE);
        }

        var grid = new UnifiedBasinStaticGrid(descriptor, cells);
        var storm = new RockiesWeatherModel(Seed, startDayOfYear: Fraction.Of(200), startHourOfDay: HourOfDay.Hours(15))
        {
            Override = RockiesWeatherOverride.SummerMonsoonStorm,
        };
        double rainMinute1 = BilinearRainM3(storm, side, WorldTimeSeconds.Zero);
        Assert.True(rainMinute1 > 0.0);

        string cachePath = Path.Combine(Path.GetTempPath(), Path.GetRandomFileName());
        try
        {
            using var gpu = new GpuWatershedCompute { ExerciseSparseStorage = true };
            gpu.LoadSubBasin(grid, initial);
            double startWater = WatershedExperiment.AccountedWaterM3(gpu.ReadBackFullDynamicState());
            gpu.AdvanceCanonicalMinutes(1, storm, WorldTimeSeconds.Zero);
            gpu.PublishResidentHydrology();

            var stats = gpu.ReadAdaptiveStats();
            var minute1Dyn = gpu.ReadBackFullDynamicState();
            double[] minute1Bed = ReadAllBedChanges(gpu, grid);

            output.WriteLine(
                $"ValleyStormAndCreek: activeParents={stats.ActiveParents} activeCells={gpu.ActiveCellsCount} " +
                $"L=[{string.Join(",", stats.Levels)}] K=[{string.Join(",", stats.Clocks)}]");

            // Central creek automatically refines to L0 (0.5 m) and k=0 while outer calm hillslopes stay coarse & slow.
            Assert.True(stats.Levels[0] > 0u, "Expected eroding central creek to promote to L0 (0.5 m).");
            Assert.True(stats.Levels[3] + stats.Levels[4] + stats.Levels[5] > 0u,
                $"Expected calm hillslopes to stay coarse (L3..L5), got L=[{string.Join(",", stats.Levels)}].");
            Assert.True(gpu.ActiveCellsCount < 16 * count / 2,
                $"Expected mixed-resolution active cells well below uniform L0 ({16 * count}), got {gpu.ActiveCellsCount}.");
            Assert.True(stats.Clocks[0] > 0u, "Expected eroding L0 creek cells pinned to clock k=0.");
            Assert.True(stats.Clocks[2] + stats.Clocks[3] + stats.Clocks[4] > 0u,
                $"Expected calm hillslopes on coarser LTS clocks, got K=[{string.Join(",", stats.Clocks)}].");

            // Water conservation across rainstorm + infiltration + mixed AMR/LTS.
            double waterGain = WatershedExperiment.AccountedWaterM3(minute1Dyn) - startWater;
            Assert.InRange(Math.Abs(waterGain - rainMinute1) / rainMinute1, 0.0, 1e-4);
            Assert.InRange(Math.Abs((startWater + waterGain) - (startWater + rainMinute1)) / (startWater + rainMinute1), 0.0, 1e-5);

            // Real Wong-Parker bedload moves and conserves solids in the central creek; calm hillslopes remain untouched.
            double eroded = SolidArea * minute1Bed.Sum(v => Math.Max(0.0, -v));
            double deposited = SolidArea * minute1Bed.Sum(v => Math.Max(0.0, v));
            Assert.True(eroded > 0.001 && deposited > 0.001,
                $"Expected real bedload erosion & deposition in central creek, got eroded={eroded:F6} m3 deposited={deposited:F6} m3.");
            Assert.InRange(Math.Abs(eroded - deposited) / eroded, 0.0, 1e-5);

            for (int i = 0; i < count; i++)
            {
                int x = i % side;
                if (Math.Abs(x - midX) >= 10)
                {
                    for (int k = 0; k < 16; k++)
                        Assert.Equal(0.0, minute1Bed[16 * i + k]);
                }
            }

            // Bit-exact V38 disk cache save & reload across mixed resolutions and LTS clocks.
            Assert.True(gpu.SaveToDiskCache(cachePath, Seed, 200, 15.0, storm.Override, cachedWorldTimeSec: 60.0));
            gpu.AdvanceCanonicalMinutes(1, storm, WorldTimeSeconds.Seconds(60));
            gpu.PublishResidentHydrology();
            var continuousDyn = gpu.ReadBackFullDynamicState();
            double[] continuousBed = ReadAllBedChanges(gpu, grid);

            using var restored = new GpuWatershedCompute { ExerciseMappedPublication = true, ExerciseSparseStorage = true };
            Assert.True(restored.TryLoadFromDiskCache(
                cachePath, Seed, 200, 15.0, storm.Override,
                descriptor.CellCenterWorldXMeters(midX), descriptor.CellCenterWorldZMeters(side / 2),
                out _, out double elapsed));
            Assert.Equal(60.0, elapsed);
            restored.AdvanceCanonicalMinutes(1, storm, WorldTimeSeconds.Seconds(elapsed));
            restored.PublishResidentHydrology();
            var reloadedDyn = restored.ReadBackFullDynamicState();
            double[] reloadedBed = ReadAllBedChanges(restored, grid);

            Assert.Equal(continuousDyn, reloadedDyn);
            Assert.Equal(continuousBed, reloadedBed);
        }
        finally
        {
            File.Delete(cachePath);
            File.Delete(cachePath + ".tmp");
        }
    }

    [Fact]
    public void UpstreamChurnTree_ScalesCheckIntervalFromUpstreamActivity()
    {
        const int pages = 5;
        const int side = StageBL3Container.SideL0;
        const int width = pages * side, height = side;
        const int cellCount = pages * side * side;

        // Build a 5-page steepest-descent drainage chain (page 0 -> 1 -> 2 -> 3 -> 4).
        var denseStatics = new GpuWatershedCompute.GpuStaticCell[cellCount];
        for (int z = 0; z < height; z++)
        for (int x = 0; x < width; x++)
        {
            int page = x / side;
            denseStatics[z * width + x] = new GpuWatershedCompute.GpuStaticCell
            {
                Elev = 3000.0f - 50.0f * page,
                PackedBioFlags = 0x01000000u,
            };
        }

        // Identical physical chain packed in reversed page-directory order to prove observer/storage independence.
        var reversedDir = new int[pages];
        var reversedStatics = new GpuWatershedCompute.GpuStaticCell[cellCount];
        for (int physPage = 0; physPage < pages; physPage++)
        {
            int storedNode = pages - 1 - physPage;
            reversedDir[physPage] = storedNode * 729 + 1;
            int start = storedNode * 729;
            for (int k = 0; k < 729; k++)
            {
                reversedStatics[start + k] = new GpuWatershedCompute.GpuStaticCell
                {
                    Elev = 3000.0f - 50.0f * physPage,
                    PackedBioFlags = 0x01000000u,
                };
            }
        }

        var denseTree = GpuWatershedCompute.L3UpstreamTree.Build(width, height, cellCount, [], denseStatics);
        var reversedTree = GpuWatershedCompute.L3UpstreamTree.Build(width, height, cellCount, reversedDir, reversedStatics);

        Assert.Equal(pages, denseTree.L3Count);
        Assert.Equal(new[] { 1, 2, 3, 4, -1 }, denseTree.Receiver.ToArray());
        Assert.Equal(new[] { 0, 1, 2, 3, 4 }, denseTree.TopoOrder.ToArray());

        void AssertObserverIndependent()
        {
            for (int physPage = 0; physPage < pages; physPage++)
            {
                int storedNode = pages - 1 - physPage;
                Assert.Equal(denseTree.CheckSlots[physPage], reversedTree.CheckSlots[storedNode]);
                Assert.Equal(denseTree.DueFlags[physPage], reversedTree.DueFlags[storedNode]);
            }
        }

        void StepBoth(uint activeHead, uint changedHead, uint elapsedQuarterTicks = 1u)
        {
            var denseChurn = new GpuWatershedCompute.GpuL3Churn[pages];
            var revChurn = new GpuWatershedCompute.GpuL3Churn[pages];
            denseChurn[0] = new GpuWatershedCompute.GpuL3Churn { ActiveParents = activeHead, ChangedParents = changedHead };
            revChurn[pages - 1] = denseChurn[0];
            denseTree.StepQuarterSecond(denseChurn, forceAllDue: false, elapsedQuarterTicks: elapsedQuarterTicks);
            reversedTree.StepQuarterSecond(revChurn, forceAllDue: false, elapsedQuarterTicks: elapsedQuarterTicks);
            AssertObserverIndependent();
        }

        // 1. 100% upstream churn -> slot 0 (0.25 s) propagated across the entire chain.
        denseTree.Reset();
        reversedTree.Reset();
        StepBoth(activeHead: 100u, changedHead: 100u);
        for (int p = 0; p < pages; p++)
        {
            Assert.Equal((byte)0, denseTree.CheckSlots[p]);
            Assert.Equal(1u, denseTree.DueFlags[p]);
        }

        // 2. 50% upstream churn -> slot 3 (2.0 s = 8 quarter-second ticks).
        denseTree.Reset();
        reversedTree.Reset();
        StepBoth(activeHead: 100u, changedHead: 50u);
        for (int p = 0; p < pages; p++)
            Assert.Equal((byte)3, denseTree.CheckSlots[p]);

        // Verify due fires at exact 2.0 s boundary (qTick = 8) under sustained 50% rolling churn.
        int dueAtTicks = 0;
        for (int step = 2; step <= 8; step++)
        {
            // Keep rolling 8-tick sum at 50 changed / 100 active (first step already contributed 50).
            StepBoth(activeHead: 100u, changedHead: 0u);
            if (denseTree.DueFlags[pages - 1] != 0u) dueAtTicks = step;
        }
        Assert.Equal(8, dueAtTicks);
        Assert.Equal((byte)3, denseTree.CheckSlots[pages - 1]);

        // 3. 0% upstream churn -> slot 6 (16.0 s = 64 quarter-second ticks).
        denseTree.Reset();
        reversedTree.Reset();
        StepBoth(activeHead: 100u, changedHead: 0u);
        for (int p = 0; p < pages; p++)
            Assert.Equal((byte)6, denseTree.CheckSlots[p]);

        int firstCalmDue = 0;
        for (int step = 2; step <= 64; step++)
        {
            StepBoth(activeHead: 100u, changedHead: 0u);
            if (denseTree.DueFlags[pages - 1] != 0u && firstCalmDue == 0) firstCalmDue = step;
        }
        Assert.Equal(64, firstCalmDue);

        // 4. Verify real-time alignment when syncPeriod > 0.25 s (elapsedQuarterTicks = 4 => 1.0 s/call -> 16 calls = 16 s).
        denseTree.Reset();
        reversedTree.Reset();
        int firstSyncedDue = 0;
        for (int sec = 1; sec <= 16; sec++)
        {
            StepBoth(activeHead: 100u, changedHead: 0u, elapsedQuarterTicks: 4u);
            if (denseTree.DueFlags[pages - 1] != 0u && firstSyncedDue == 0) firstSyncedDue = sec;
        }
        Assert.Equal(16, firstSyncedDue);
    }

    [Fact]
    public void LakeAtRest_AcrossMixedResolutions_HasZeroSpuriousFlow()
    {
        const int side = 64, count = side * side, midX = side / 2;
        const double bedElev = 2800.0;
        const double lakeDepth = 1.0;
        const double expectedStage = bedElev + lakeDepth;
        var area = AreaM2.SquareMeters(4 * count);
        var descriptor = new UnifiedSubBasinDescriptor(
            UnifiedSubBasinId.FromPourPoint(12, 12),
            Meter.Zero, Meter.Zero, side, side, WorldGrid.L0Meters,
            area, area, count, 0, 0,
            Meter.Create(2799), Meter.Create(2802), Meter.Create(2800),
            outflowCells: []);

        var cells = Enumerable.Repeat(WatershedExperiment.Bed(bedElev), count).ToArray();
        var initial = Enumerable.Repeat(WatershedExperiment.Store(depth: lakeDepth), count).ToArray();

        // Surveyed 0.5 m micro-channel forcing L0 along x=32, z=16..47 with zero-mean dyadic bed departures.
        var patches = new Dictionary<int, RefinedBedPatch>();
        for (int z = 16; z < 48; z++)
        {
            var columns = new BedDeparture[16];
            for (int k = 0; k < 16; k++)
                columns[k] = new BedDeparture(Meter.Create((k & 3) == 1 ? -0.375 : 0.125), Meter.Zero);
            patches.Add(z * side + midX, new RefinedBedPatch(4, columns));
        }

        var grid = new UnifiedBasinStaticGrid(descriptor, cells, new RefinedBed(patches));
        using var gpu = new GpuWatershedCompute();
        gpu.LoadSubBasin(grid, initial);
        gpu.AdvanceCanonicalMinutes(1, WatershedExperiment.SummerNoon(), WorldTimeSeconds.Zero);
        gpu.PublishResidentHydrology();

        var stats = gpu.ReadAdaptiveStats();
        var end = gpu.ReadBackFullDynamicState();

        output.WriteLine(
            $"LakeAtRest: activeParents={stats.ActiveParents} activeCells={gpu.ActiveCellsCount} " +
            $"L=[{string.Join(",", stats.Levels)}] K=[{string.Join(",", stats.Clocks)}]");

        // Verify coarse and fine levels coexist across the mixed-resolution lake.
        Assert.True(stats.Levels[0] > 0u, "Expected surveyed micro-channel cells at L0 (0.5 m).");
        Assert.True(stats.Levels[1] > 0u, "Expected 2:1 transition collar at L1 (1 m).");
        Assert.True(stats.Levels[2] > 0u, "Expected 2:1 transition collar at L2 (2 m).");
        Assert.True(stats.Levels[3] + stats.Levels[4] + stats.Levels[5] > 0u,
            $"Expected outer calm lake to coarsen to L3..L5, got L=[{string.Join(",", stats.Levels)}].");

        // Exact hydrostatic lake-at-rest: zero spurious discharge and unchanged depth everywhere.
        for (int i = 0; i < count; i++)
        {
            Assert.Equal(0.0, end[i].QxM2PerSec.ToDisplayDouble());
            Assert.Equal(0.0, end[i].QzM2PerSec.ToDisplayDouble());
            Assert.Equal(lakeDepth, end[i].SurfaceDepthMeters.Meters().ToDisplayDouble(), 6);
        }

        // Exact TryReadWetDepths and TrySampleSurfaceStageAt on L0 micro-channel and L1..L5 coarse lake cells.
        var depths = new Meter[16];
        Meter patchX = descriptor.CellCenterWorldXMeters(midX);
        Meter patchZ = descriptor.CellCenterWorldZMeters(32);
        Assert.True(gpu.TryReadWetDepths(patchX, patchZ, depths));
        for (int k = 0; k < 16; k++)
        {
            double expectedH = (k & 3) == 1 ? 1.375 : 0.875;
            Assert.Equal(expectedH, depths[k].Meters().ToDisplayDouble(), 6);
            Meter subX = patchX + Meter.Create(0.5 * (k & 3) - 0.75);
            Meter subZ = patchZ + Meter.Create(0.5 * (k >> 2) - 0.75);
            Assert.True(gpu.TrySampleSurfaceStageAt(subX, subZ, out Meter subStage));
            Assert.Equal(expectedStage, subStage.Meters().ToDisplayDouble(), 6);
        }

        // Sample L1 (midX + 1), L2 (midX + 2), L3/L4/L5 (midX + 4, 8, 20) coarse neighbors.
        foreach (int offset in new[] { 1, 2, 4, 8, 20 })
        {
            Meter cx = descriptor.CellCenterWorldXMeters(midX + offset);
            Meter cz = descriptor.CellCenterWorldZMeters(32);
            Assert.True(gpu.TryReadWetDepths(cx, cz, depths));
            Assert.All(depths, h => Assert.Equal(lakeDepth, h.Meters().ToDisplayDouble(), 6));
            Assert.True(gpu.TrySampleSurfaceStageAt(cx, cz, out Meter stage));
            Assert.Equal(expectedStage, stage.Meters().ToDisplayDouble(), 6);
        }
    }
}
