using MikeSurvival.GpuCompute;

namespace MikeSurvival.Model.Tests;

[Collection("VulkanGpu")]
public sealed class OutletRoutingTests
{
    private const int Width = 54;
    private const int Height = 27;
    private const int Row = 13;
    private const int CellCount = Width * Height;
    private const int West = Row * Width;
    private const int East = West + Width - 1;

    private static readonly UnifiedOutletFace Left = new(West, -1, 0, Meter.Create(2500.23), Meter.Create(2));
    private static readonly UnifiedOutletFace Right = new(East, 1, 0, Meter.Create(2500.03), Meter.Create(2));
    // Internal page-seam face pointing from cell (West + 26) to its represented east neighbor (West + 27);
    // UnifiedBasinStaticGrid strips it when both pages belong to the joined basin.
    private static readonly UnifiedOutletFace Seam = new(West + 26, 1, 0, Meter.Create(2499.9), Meter.Create(2));

    private static UnifiedBasinStaticGrid CreateJoinedGrid(bool reverse, params UnifiedOutletFace[] faces)
    {
        UnifiedSubBasinDescriptor descriptor = WatershedExperiment.CreateBoxDescriptor(
            id: UnifiedSubBasinId.FromPourPoint(0, 0),
            originXMeters: Meter.Zero,
            originZMeters: Meter.Zero,
            gridWidth: Width,
            gridHeight: Height,
            minElevAslMeters: Meter.Create(2500),
            maxElevAslMeters: Meter.Create(2501),
            pourPointElevAslMeters: Meter.Create(2500.265),
            pourPointCellX: 0,
            pourPointCellZ: Row,
            inBasinCellCount: CellCount,
            outletFaces: faces,
            l3Extent: new UnifiedSubBasinL3Extent(
                MinL3Ix: 0,
                MaxL3Ix: 1,
                MinL3Iz: 0,
                MaxL3Iz: 0,
                OriginL3Ix: 0,
                OriginL3Iz: 0,
                PourPointL3Ix: 0,
                PourPointL3Iz: 0,
                InteriorL3Cells: reverse ? [(1, 0), (0, 0)] : [(0, 0), (1, 0)]));
        return new UnifiedBasinStaticGrid(descriptor, RefinedBed.Empty, (g, i) =>
        {
            int k = g.Logical(i);
            int x = k % Width;
            if (k / Width != Row)
                return WatershedExperiment.Bed(2501);
            return WatershedExperiment.Bed(
                2500 + 0.005 * (53 - x) + (x == 26 ? 0.5 : 0),
                regolithDepthMeters: 0.9,
                d50Meters: 0.0015);
        });
    }

    [Fact]
    public void JoinedPages_ExchangeWaterAndBedloadAfterCut_AndCountOnlyExteriorLosses()
    {
        // A narrow swale crosses two 54 m pages. Both ends have surveyed
        // exits. The saddle at the page seam initially separates the pools.
        using var gpu = new GpuWatershedCompute();

        (UnifiedCell2mDynamic[] End, double[] Bed) Run(bool reverse, bool cut)
        {
            UnifiedBasinStaticGrid grid = reverse
                ? CreateJoinedGrid(true, Right, Left)
                : CreateJoinedGrid(false, Seam, Left, Right);
            // ResolveBoundary drops the interior Seam face so only the two exterior faces remain.
            Assert.Equal(new[] { Left, Right }, grid.Descriptor.OutletFaces);

            var initial = new UnifiedCell2mDynamic[CellCount];
            for (int x = 0; x < Width; x++)
            {
                initial[grid.Pack(West + x)] = WatershedExperiment.Store(
                    surfaceDepthMeters: x < 26 ? 0.28 : x == 26 ? 0 : 0.12,
                    soilWaterMeters: 0.1);
            }

            gpu.LoadSubBasin(grid, initial);
            if (cut)
                Assert.True(gpu.UploadTerrainDelta2m(Meter.Create(53), Meter.Create(27), Meter.Create(-0.5)));
            gpu.AdvanceCanonicalMinutes(1, WatershedExperiment.SummerNoon(), WorldTimeSeconds.Zero);
            gpu.PublishResidentHydrology();

            UnifiedCell2mDynamic[] raw = gpu.ReadBackFullDynamicState();
            UnifiedCell2mDynamic[] end = Enumerable.Range(0, CellCount).Select(i => raw[grid.Pack(i)]).ToArray();
            var bed = new double[Width];
            for (int x = 0; x < Width; x++)
            {
                Assert.True(gpu.TrySampleMeanBedDeltaMeters(Meter.Create(2 * x + 1), Meter.Create(27), out Meter delta));
                bed[x] = delta.Meters().ToDisplayDouble();
            }

            var diagnostics = gpu.ReadAdaptiveDiagnostics();
            UnifiedCell2mDynamic[] east = end.Skip(West + 27).Take(27).ToArray();
            // AccountedWater includes the loss ledger, so outflow from the
            // east end cannot mask an influx across the internal seam.
            double initialEast = WatershedExperiment.AccountedWaterM3(
                Enumerable.Range(27, 27).Select(x => initial[grid.Pack(West + x)]).ToArray());
            double crossWater = WatershedExperiment.AccountedWaterM3(east) - initialEast;
            double water = WatershedExperiment.AccountedWaterM3(end) - WatershedExperiment.AccountedWaterM3(initial);
            double solids = WatershedExperiment.ParentCellSolidAreaM2 * bed.Sum() + diagnostics.SedimentOutflowM3;

            Assert.InRange(Math.Abs(water), 0, 1e-5);
            Assert.InRange(Math.Abs(solids), 0, 1e-8);
            Assert.True(diagnostics.SedimentOutflowM3 > 0);
            Assert.True(end[West].LossAccumMeters.Meters().ToDisplayDouble() > 0.1
                && end[East].LossAccumMeters.Meters().ToDisplayDouble() > 0.1);
            if (cut)
            {
                Assert.True(crossWater > 1);
                Assert.True(WatershedExperiment.ParentCellSolidAreaM2 * bed.Skip(27).Sum() > 1e-6);
            }
            else
            {
                Assert.InRange(Math.Abs(crossWater), 0, 1e-5);
                Assert.Equal(Meter.Zero, end[West + 26].SurfaceDepthMeters);
            }

            return (end, bed);
        }

        Run(false, false);
        (UnifiedCell2mDynamic[] End, double[] Bed) opened = Run(false, true);
        (UnifiedCell2mDynamic[] End, double[] Bed) reordered = Run(true, true);
        Assert.Equal(opened.End, reordered.End);
        Assert.Equal(opened.Bed, reordered.Bed);
    }

    [Fact]
    public void OpposingOutfalls_RespectTheLocalSillAndFreshBedThroughRestart()
    {
        // The wet half of each end parent faces outwards. The central rock
        // isolates their discharges. The right free surface starts below its sill.
        var left = new UnifiedOutletFace(0, -1, 0, Meter.Create(2499.75), Meter.Create(2));
        var right = new UnifiedOutletFace(2, 1, 0, Meter.Create(2500.125), Meter.Create(2));

        UnifiedSubBasinDescriptor Domain(UnifiedOutletFace second) => WatershedExperiment.CreateBoxDescriptor(
            id: UnifiedSubBasinId.FromPourPoint(1, 0),
            originXMeters: Meter.Zero,
            originZMeters: Meter.Zero,
            gridWidth: 3,
            gridHeight: 1,
            minElevAslMeters: Meter.Create(2500),
            maxElevAslMeters: Meter.Create(2501),
            pourPointElevAslMeters: Meter.Create(2500),
            outletFaces: [second, left]);

        UnifiedSubBasinDescriptor descriptor = Domain(right);
        Assert.Throws<InvalidOperationException>(() => descriptor.OutletStepX);
        Assert.Throws<ArgumentException>(() => Domain(left));
        Assert.Throws<ArgumentException>(() => Domain(right with { ControlAslMeters = null, ControlDistanceMeters = Meter.Zero }));
        Assert.Throws<ArgumentOutOfRangeException>(() => Domain(right with { ControlAslMeters = Meter.Create(double.PositiveInfinity) }));
        Assert.Throws<ArgumentException>(() => Domain(right with { ControlDistanceMeters = Meter.Zero }));
        Assert.Throws<ArgumentException>(() => Domain(right with { StepZ = -1 }));

        RefinedBedPatch Patch(int sign) => new(4, Enumerable.Range(0, 16).Select(k =>
            new BedDeparture(Meter.Create(sign * (k % 4 - 1.5) > 0 ? -0.25 : 0.25), Meter.Zero)).ToArray());
        var patches = new RefinedBed(new Dictionary<int, RefinedBedPatch> { [0] = Patch(-1), [2] = Patch(1) });
        UnifiedCell2mStatic[] bed = [WatershedExperiment.Bed(2500), WatershedExperiment.Bed(2501), WatershedExperiment.Bed(2500)];
        UnifiedCell2mDynamic[] initial = [WatershedExperiment.Store(surfaceDepthMeters: 0.1), UnifiedCell2mDynamic.Dry, WatershedExperiment.Store(surfaceDepthMeters: 0.1)];
        RockiesWeatherModel weather = WatershedExperiment.SummerNoon();
        using var gpu = new GpuWatershedCompute();
        using var cache = new TempCacheFile();

        gpu.LoadSubBasin(new UnifiedBasinStaticGrid(descriptor, bed, patches), initial);
        Assert.True(gpu.SaveToDiskCache(cache.Path, 20260412, 170, 12, weather.Override));
        Assert.False(gpu.TryLoadInitialWatershed(
            cache.Path, 20260412, 170, 12, weather.Override,
            Domain(right with { ControlAslMeters = Meter.Create(2499.75) })));
        Assert.False(gpu.TryLoadInitialWatershed(
            cache.Path, 20260412, 170, 12, weather.Override,
            Domain(right with { StepX = 0, StepZ = 1 })));
        Assert.True(gpu.TryLoadInitialWatershed(cache.Path, 20260412, 170, 12, weather.Override, descriptor));
        Assert.True(gpu.TrySetPrimaryResidentSubBasin(descriptor.Id));
        gpu.AdvanceCanonicalMinutes(1, weather, WorldTimeSeconds.Zero);

        UnifiedCell2mDynamic[] first = gpu.ReadBackFullDynamicState();
        Assert.InRange(first[0].SurfaceDepthMeters.Meters().ToDisplayDouble(), 0, 0.01);
        Assert.Equal(0.1, first[2].SurfaceDepthMeters.Meters().ToDisplayDouble(), 6);
        Assert.Equal(0.8, WatershedExperiment.AccountedWaterM3(first), 5);
        Assert.True(gpu.SaveToDiskCache(cache.Path, 20260412, 170, 12, weather.Override, 60));

        UnifiedCell2mDynamic[] RaiseAndDrain()
        {
            Assert.True(gpu.UploadTerrainDelta2m(Meter.Create(5), Meter.Create(1), Meter.Create(0.5)));
            gpu.AdvanceCanonicalMinutes(1, weather, WorldTimeSeconds.Seconds(60));
            return gpu.ReadBackFullDynamicState();
        }

        UnifiedCell2mDynamic[] disturbed = RaiseAndDrain();
        Assert.InRange(disturbed[2].SurfaceDepthMeters.Meters().ToDisplayDouble(), 0, 0.01);
        Assert.Equal(0.8, WatershedExperiment.AccountedWaterM3(disturbed), 5);
        Assert.True(gpu.TryLoadFromDiskCache(
            cache.Path, 20260412, 170, 12, weather.Override,
            Meter.Create(1), Meter.Create(1), out UnifiedSubBasinDescriptor? restored, out double seconds));
        Assert.Equal(60d, seconds);
        Assert.Equal(descriptor.OutletFaces, restored!.OutletFaces);
        Assert.Equal(disturbed, RaiseAndDrain());

        // With an impassable second sill, the original single physical
        // outfall accounts for all the discharge in the first minute.
        UnifiedSubBasinDescriptor single = WatershedExperiment.CreateBoxDescriptor(
            id: descriptor.Id,
            originXMeters: Meter.Zero,
            originZMeters: Meter.Zero,
            gridWidth: 3,
            gridHeight: 1,
            minElevAslMeters: Meter.Create(2500),
            maxElevAslMeters: Meter.Create(2501),
            pourPointElevAslMeters: Meter.Create(2500),
            outletFaces: [left]);
        gpu.LoadSubBasin(new UnifiedBasinStaticGrid(single, bed, patches), initial);
        gpu.AdvanceCanonicalMinutes(1, weather, WorldTimeSeconds.Zero);
        Assert.Equal(first, gpu.ReadBackFullDynamicState());
    }
}
