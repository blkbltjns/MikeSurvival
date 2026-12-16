using MikeSurvival.GpuCompute;

namespace MikeSurvival.Model.Tests;

[Collection("VulkanGpu")]
public sealed class OutletRoutingTests
{
    private const int Width = 54, Height = 27, Row = 13;
    private const int N = Width * Height, West = Row * Width, East = West + Width - 1;
    private const double SolidAreaM2 = 4 * (1 - 0.35);
    private static Meter M(double v) => Meter.Create(v);
    private static double D(Meter v) => v.Meters().ToDisplayDouble();
    private static readonly UnifiedOutletFace Left = new(West, -1, 0, M(2500.23), M(2));
    private static readonly UnifiedOutletFace Right = new(East, 1, 0, M(2500.03), M(2));
    private static readonly UnifiedOutletFace Seam = new(West + 26, 1, 0, M(2499.9), M(2));

    private static UnifiedBasinStaticGrid Grid(bool reverse, params UnifiedOutletFace[] faces)
    {
        var area = AreaM2.SquareMeters(4 * N);
        var descriptor = new UnifiedSubBasinDescriptor(UnifiedSubBasinId.FromPourPoint(0, 0),
            Meter.Zero, Meter.Zero, Width, Height, WorldGrid.L0Meters, area, area, N, 0, Row,
            M(2500), M(2501), M(2500.265), maxL3Ix: 1,
            interiorL3Cells: reverse ? [(1, 0), (0, 0)] : [(0, 0), (1, 0)], outletFaces: faces);
        return new UnifiedBasinStaticGrid(descriptor, RefinedBed.Empty, (g, i) =>
        {
            int k = g.Logical(i), x = k % Width;
            if (k / Width != Row) return WatershedExperiment.Bed(2501);
            return WatershedExperiment.Bed(2500 + 0.005 * (53 - x) + (x == 26 ? 0.5 : 0), 0.9, d50: 0.0015);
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
            var grid = reverse ? Grid(true, Right, Left) : Grid(false, Seam, Left, Right);
            Assert.Equal(new[] { Left, Right }, grid.Descriptor.OutletFaces);
            var initial = new UnifiedCell2mDynamic[N];
            for (int x = 0; x < Width; x++)
                initial[grid.Pack(West + x)] = WatershedExperiment.Store(x < 26 ? 0.28 : x == 26 ? 0 : 0.12, 0.1);
            gpu.LoadSubBasin(grid, initial);
            if (cut) Assert.True(gpu.UploadTerrainDelta2m(M(53), M(27), M(-0.5)));
            gpu.AdvanceCanonicalMinutes(1, WatershedExperiment.SummerNoon(), WorldTimeSeconds.Zero);
            gpu.PublishResidentHydrology();
            var raw = gpu.ReadBackFullDynamicState();
            var end = Enumerable.Range(0, N).Select(i => raw[grid.Pack(i)]).ToArray();
            var bed = new double[Width];
            for (int x = 0; x < Width; x++)
            {
                Assert.True(gpu.TrySampleMeanBedDeltaMeters(M(2 * x + 1), M(27), out var delta));
                bed[x] = D(delta);
            }
            var diagnostics = gpu.ReadAdaptiveDiagnostics();
            var east = end.Skip(West + 27).Take(27).ToArray();
            // AccountedWater includes the loss ledger, so outflow from the
            // east end cannot mask an influx across the internal seam.
            double initialEast = WatershedExperiment.AccountedWaterM3(
                Enumerable.Range(27, 27).Select(x => initial[grid.Pack(West + x)]).ToArray());
            double crossWater = WatershedExperiment.AccountedWaterM3(east) - initialEast;
            double water = WatershedExperiment.AccountedWaterM3(end) - WatershedExperiment.AccountedWaterM3(initial);
            double solids = SolidAreaM2 * bed.Sum() + diagnostics.SedimentOutflowM3;
            Assert.InRange(Math.Abs(water), 0, 1e-5);
            Assert.InRange(Math.Abs(solids), 0, 1e-8);
            Assert.True(diagnostics.SedimentOutflowM3 > 0);
            Assert.True(D(end[West].LossAccumMeters) > 0.1 && D(end[East].LossAccumMeters) > 0.1);
            if (cut)
            {
                Assert.True(crossWater > 1);
                Assert.True(SolidAreaM2 * bed.Skip(27).Sum() > 1e-6);
            }
            else
            {
                Assert.InRange(Math.Abs(crossWater), 0, 1e-5);
                Assert.Equal(Meter.Zero, end[West + 26].SurfaceDepthMeters);
            }
            return (end, bed);
        }

        Run(false, false);
        var opened = Run(false, true);
        var reordered = Run(true, true);
        Assert.Equal(opened.End, reordered.End);
        Assert.Equal(opened.Bed, reordered.Bed);
    }

    [Fact]
    public void OpposingOutfalls_RespectTheLocalSillAndFreshBedThroughRestart()
    {
        // The wet half of each end parent faces outwards. The central rock
        // isolates their discharges. The right free surface starts below its sill.
        var left = new UnifiedOutletFace(0, -1, 0, M(2499.75), M(2));
        var right = new UnifiedOutletFace(2, 1, 0, M(2500.125), M(2));
        var area = AreaM2.SquareMeters(12);
        UnifiedSubBasinDescriptor Domain(UnifiedOutletFace second) => new(
            UnifiedSubBasinId.FromPourPoint(1, 0), Meter.Zero, Meter.Zero, 3, 1, WorldGrid.L0Meters,
            area, area, 3, 0, 0, M(2500), M(2501), M(2500), outletFaces: [second, left]);
        var d = Domain(right);
        Assert.Throws<InvalidOperationException>(() => d.OutletStepX);
        Assert.Throws<ArgumentException>(() => Domain(left));
        Assert.Throws<ArgumentException>(() => Domain(right with { ControlAslMeters = null, ControlDistanceMeters = Meter.Zero }));
        Assert.Throws<ArgumentException>(() => Domain(right with { ControlAslMeters = M(double.PositiveInfinity) }));
        Assert.Throws<ArgumentException>(() => Domain(right with { ControlDistanceMeters = Meter.Zero }));
        Assert.Throws<ArgumentException>(() => Domain(right with { StepZ = -1 }));
        RefinedBedPatch Patch(int sign) => new(4, Enumerable.Range(0, 16).Select(k =>
            new BedDeparture(M(sign * (k % 4 - 1.5) > 0 ? -0.25 : 0.25), Meter.Zero)).ToArray());
        var patches = new RefinedBed(new Dictionary<int, RefinedBedPatch> { [0] = Patch(-1), [2] = Patch(1) });
        var bed = new[] { WatershedExperiment.Bed(2500), WatershedExperiment.Bed(2501), WatershedExperiment.Bed(2500) };
        var initial = new[] { WatershedExperiment.Store(0.1), UnifiedCell2mDynamic.Dry, WatershedExperiment.Store(0.1) };
        var weather = WatershedExperiment.SummerNoon();
        using var gpu = new GpuWatershedCompute();
        var file = Path.Combine(Path.GetTempPath(), Path.GetRandomFileName());
        try
        {
            gpu.LoadSubBasin(new UnifiedBasinStaticGrid(d, bed, patches), initial);
            Assert.True(gpu.SaveToDiskCache(file, 20260412, 170, 12, weather.Override));
            Assert.False(gpu.TryLoadInitialWatershed(file, 20260412, 170, 12, weather.Override,
                Domain(right with { ControlAslMeters = M(2499.75) })));
            Assert.False(gpu.TryLoadInitialWatershed(file, 20260412, 170, 12, weather.Override,
                Domain(right with { StepX = 0, StepZ = 1 })));
            Assert.True(gpu.TryLoadInitialWatershed(file, 20260412, 170, 12, weather.Override, d));
            Assert.True(gpu.TrySetPrimaryResidentSubBasin(d.Id));
            gpu.AdvanceCanonicalMinutes(1, weather, WorldTimeSeconds.Zero);
            var first = gpu.ReadBackFullDynamicState();
            Assert.InRange(D(first[0].SurfaceDepthMeters), 0, 0.01);
            Assert.Equal(0.1, D(first[2].SurfaceDepthMeters), 6);
            Assert.Equal(0.8, WatershedExperiment.AccountedWaterM3(first), 5);
            Assert.True(gpu.SaveToDiskCache(file, 20260412, 170, 12, weather.Override, 60));
            UnifiedCell2mDynamic[] RaiseAndDrain()
            {
                Assert.True(gpu.UploadTerrainDelta2m(M(5), M(1), M(0.5)));
                gpu.AdvanceCanonicalMinutes(1, weather, WorldTimeSeconds.Seconds(60));
                return gpu.ReadBackFullDynamicState();
            }
            var disturbed = RaiseAndDrain();
            Assert.InRange(D(disturbed[2].SurfaceDepthMeters), 0, 0.01);
            Assert.Equal(0.8, WatershedExperiment.AccountedWaterM3(disturbed), 5);
            Assert.True(gpu.TryLoadFromDiskCache(file, 20260412, 170, 12, weather.Override,
                M(1), M(1), out var restored, out var seconds));
            Assert.Equal(60d, seconds);
            Assert.Equal(d.OutletFaces, restored!.OutletFaces);
            Assert.Equal(disturbed, RaiseAndDrain());

            // With an impassable second sill, the original single physical
            // outfall accounts for all the discharge in the first minute.
            var single = new UnifiedSubBasinDescriptor(d.Id, Meter.Zero, Meter.Zero, 3, 1,
                WorldGrid.L0Meters, area, area, 3, 0, 0, M(2500), M(2501), M(2500),
                outletStepX: -1, outletControlAslMeters: left.ControlAslMeters,
                outletControlDistanceMeters: left.ControlDistanceMeters);
            gpu.LoadSubBasin(new UnifiedBasinStaticGrid(single, bed, patches), initial);
            gpu.AdvanceCanonicalMinutes(1, weather, WorldTimeSeconds.Zero);
            Assert.Equal(first, gpu.ReadBackFullDynamicState());
        }
        finally
        {
            File.Delete(file);
            File.Delete(file + ".tmp");
        }
    }
}
